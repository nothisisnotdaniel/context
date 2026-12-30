using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Context.Tests;

/// <summary>
/// The MCP server of job 668, end to end over the protocol: the SDK's <see cref="McpClient"/> talks to
/// <see cref="ContextMcpServer"/> through two in-memory pipes; no process, no network. Each test has its own temp data
/// folder, a fixed today and a fixed zone.
/// </summary>
public sealed class McpServerTests : IDisposable
{
    // Every awaited protocol step (connect, list, call, server end) completes within this bound.
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
    private static readonly DateOnly Today = new(2026, 11, 10);
    private static readonly DateTime Now = new(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc);
    private static readonly TimeZoneInfo Zone = IcsParserTests.Zone;

    private readonly string parent;
    private readonly string root;
    private readonly FakeCommitLog log = new FakeCommitLog();

    public McpServerTests()
    {
        parent = Path.Combine(Path.GetTempPath(), "context-mcp-" + Guid.NewGuid().ToString("N"));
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

    // A client connected to a server over two pipes; disposing it closes the client and waits for the server's end.
    private sealed class Connection : IAsyncDisposable
    {
        public Connection(McpClient client, Task<int> server, Pipe toServer)
        {
            Client = client;
            Server = server;
            ToServer = toServer;
        }

        public McpClient Client { get; }

        public Task<int> Server { get; }

        public Pipe ToServer { get; }

        public async ValueTask DisposeAsync()
        {
            await Client.DisposeAsync();
            await ToServer.Writer.CompleteAsync();
            await Server.WaitAsync(Wait);
        }
    }

    private async Task<Connection> ConnectAsync(
        string? graphRoot = null, Func<string, TimeZoneInfo>? findSystemZone = null)
    {
        Pipe toServer = new Pipe();
        Pipe toClient = new Pipe();
        ContextMcpServer server = new ContextMcpServer(
            toServer.Reader.AsStream(),
            toClient.Writer.AsStream(),
            graphRoot ?? root,
            Today,
            Zone,
            log,
            findSystemZone);
        Task<int> run = server.RunAsync(CancellationToken.None);
        McpClient client = await McpClient
            .CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()))
            .WaitAsync(Wait);
        return new Connection(client, run, toServer);
    }

    private static async Task<CallToolResult> CallAsync(
        Connection connection, string tool, Dictionary<string, object?>? arguments = null) =>
        await connection.Client.CallToolAsync(tool, arguments ?? []).AsTask().WaitAsync(Wait);

    private static string TextOf(CallToolResult result) =>
        Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

    // The tool's JSON answer; fails when the call was a tool error.
    private static async Task<JsonElement> JsonAsync(
        Connection connection, string tool, Dictionary<string, object?>? arguments = null)
    {
        CallToolResult result = await CallAsync(connection, tool, arguments);
        string text = TextOf(result);
        Assert.True(result.IsError != true, text);
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    // The fixed error text of a tool error; fails when the call succeeded.
    private static async Task<string> ErrorAsync(
        Connection connection, string tool, Dictionary<string, object?>? arguments = null)
    {
        CallToolResult result = await CallAsync(connection, tool, arguments);
        Assert.True(result.IsError);
        return TextOf(result);
    }

    private void WriteNote(string name, string text, string? folder = null)
    {
        string path = Path.Combine([folder ?? root, .. name.Split('/')]) + ".md";
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private void AddTodo(string text, int dueDay) =>
        new TodoStore(root, () => Now).Add(text, new DateOnly(2026, 11, dueDay));

    private void WriteCalendar(string name, string text)
    {
        string folder = Path.Combine(root, CalendarStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), text);
    }

    private void WriteFeedCache(string text) => File.WriteAllText(Path.Combine(root, CalendarFeed.CacheFileName), text);

    private static string Calendar(params string[] events) =>
        "BEGIN:VCALENDAR\r\n" + string.Concat(events) + "END:VCALENDAR\r\n";

    private static string Event(string title, string start, string? location = null) =>
        $"BEGIN:VEVENT\r\nSUMMARY:{title}\r\nDTSTART{start}\r\n"
        + (location is null ? string.Empty : "LOCATION:" + location + "\r\n") + "END:VEVENT\r\n";

    private static Dictionary<string, object?> Args(params (string Name, object? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Name, p => p.Value);

    private static string[] Strings(JsonElement array) => [.. array.EnumerateArray().Select(e => e.GetString()!)];

    private static string[] Field(JsonElement array, string name) =>
        [.. array.EnumerateArray().Select(e => e.GetProperty(name).ToString())];

    // AC-2: name, version, exactly five read-only tools, no prompts and no resources.
    [Fact]
    public async Task Initialize_NameVersionAndFiveReadOnlyTools()
    {
        await using Connection connection = await ConnectAsync();

        Implementation info = Assert.IsType<Implementation>(connection.Client.ServerInfo);
        Assert.Equal("context", info.Name);
        Assert.Equal(AppVersion.Current, info.Version);
        IList<McpClientTool> tools = await connection.Client.ListToolsAsync().AsTask().WaitAsync(Wait);
        Assert.Equal(
            ["list_todos", "read_note", "search_notes", "today_calendar", "work_item"],
            tools.Select(t => t.Name).Order(StringComparer.Ordinal));
        Assert.All(tools, t => Assert.True(t.ProtocolTool.Annotations?.ReadOnlyHint));
        Assert.All(tools, t => Assert.False(t.ProtocolTool.Annotations?.DestructiveHint));
        Assert.Null(connection.Client.ServerCapabilities?.Prompts);
        Assert.Null(connection.Client.ServerCapabilities?.Resources);
        Assert.Empty(await ListOrNothingAsync(() => connection.Client.ListPromptsAsync().AsTask()));
        Assert.Empty(await ListOrNothingAsync(() => connection.Client.ListResourcesAsync().AsTask()));
    }

    // A list the server doesn't offer: either the request fails or the list is empty.
    private static async Task<IReadOnlyList<object>> ListOrNothingAsync<T>(Func<Task<IList<T>>> list)
        where T : notnull
    {
        try
        {
            return [.. (await list().WaitAsync(Wait)).Cast<object>()];
        }
        catch (McpException)
        {
            return [];
        }
    }

    // AC-2: an unknown tool is a tool error with a fixed text.
    [Fact]
    public async Task UnknownTool_FixedError()
    {
        await using Connection connection = await ConnectAsync();

        Assert.Equal("No such tool.", await ErrorAsync(connection, "write_note"));
    }

    // AC-3: hits as JSON (note, 1-based line, line text); a work item query; a date range.
    [Fact]
    public async Task Search_ReturnsHitsAsJson()
    {
        WriteNote("Plan", "# Plan\n\nBudget 2027 draft\nmore #42");
        WriteNote("Other", "# Other\nnothing to see");
        await using Connection connection = await ConnectAsync();

        JsonElement found = await JsonAsync(connection, "search_notes", Args(("query", "budget")));

        Assert.Equal("budget", found.GetProperty("query").GetString());
        JsonElement hit = Assert.Single(found.GetProperty("results").EnumerateArray());
        Assert.Equal("Plan", hit.GetProperty("note").GetString());
        Assert.Equal(3, hit.GetProperty("line").GetInt32());
        Assert.Equal("Budget 2027 draft", hit.GetProperty("text").GetString());

        JsonElement item = await JsonAsync(connection, "search_notes", Args(("query", "#42")));
        Assert.Equal(["Plan"], Field(item.GetProperty("results"), "note"));

        JsonElement inRange = await JsonAsync(
            connection, "search_notes", Args(("query", "budget"), ("from", "2000-01-01"), ("to", "2999-12-31")));
        Assert.Single(inRange.GetProperty("results").EnumerateArray());
        JsonElement outOfRange = await JsonAsync(
            connection, "search_notes", Args(("query", "budget"), ("from", "2000-01-01"), ("to", "2000-01-02")));
        Assert.Empty(outOfRange.GetProperty("results").EnumerateArray());
    }

    // AC-3: at most 50 results.
    [Fact]
    public async Task Search_AtMostFiftyResults()
    {
        for (int i = 0; i < 52; i++)
        {
            WriteNote($"Note {i:D2}", "common word here");
        }

        await using Connection connection = await ConnectAsync();

        JsonElement found = await JsonAsync(connection, "search_notes", Args(("query", "common")));

        Assert.Equal(50, found.GetProperty("results").GetArrayLength());
    }

    // AC-3: a bad query or date is a tool error with a fixed text.
    [Fact]
    public async Task Search_BadQueryOrDate_FixedErrors()
    {
        WriteNote("Plan", "Budget");
        await using Connection connection = await ConnectAsync();

        Assert.Equal(
            "Type at least 3 characters to search.",
            await ErrorAsync(connection, "search_notes", Args(("query", "ab"))));
        Assert.Equal(
            "Search text can be at most 200 characters.",
            await ErrorAsync(connection, "search_notes", Args(("query", new string('x', 201)))));
        Assert.Equal(
            "Type from and to as yyyy-MM-dd.",
            await ErrorAsync(connection, "search_notes", Args(("query", "budget"), ("from", "10.11.2026"))));
        Assert.Equal(
            "Type from and to as yyyy-MM-dd.",
            await ErrorAsync(connection, "search_notes", Args(("query", "budget"), ("to", 20261110))));
        Assert.Equal(
            "Type from and to as yyyy-MM-dd.",
            await ErrorAsync(
                connection, "search_notes", Args(("query", "budget"), ("from", "2026-11-10"), ("to", "2026-11-09"))));
    }

    // AC-4: a listed note by name, also in a folder; an unknown or sensitive name is "No such note.".
    [Fact]
    public async Task ReadNote_ListedNote_OtherwiseNoSuchNote()
    {
        WriteNote("Plan", "# Plan\nline two");
        WriteNote("work", "# work");
        WriteNote("work/Ideas", "# Ideas");
        File.WriteAllText(Path.Combine(root, "Sealed.ctxs"), "{\"v\":1,\"text\":\"c2VhbGVk\"}");
        await using Connection connection = await ConnectAsync();

        JsonElement note = await JsonAsync(connection, "read_note", Args(("name", "Plan")));
        Assert.Equal("Plan", note.GetProperty("name").GetString());
        Assert.Equal("# Plan\nline two", note.GetProperty("text").GetString());
        JsonElement nested = await JsonAsync(connection, "read_note", Args(("name", "work/Ideas")));
        Assert.Equal("work/Ideas", nested.GetProperty("name").GetString());

        Assert.Equal("No such note.", await ErrorAsync(connection, "read_note", Args(("name", "Missing"))));
        Assert.Equal("No such note.", await ErrorAsync(connection, "read_note", Args(("name", "Sealed"))));
        Assert.Equal("No such note.", await ErrorAsync(connection, "read_note", Args(("name", ""))));
        Assert.Equal("No such note.", await ErrorAsync(connection, "read_note"));
    }

    // 686 AC-8: a note with struck text (~~a~~) is read with its tildes, as written.
    [Fact]
    public async Task ReadNote_StrikethroughText_KeepsTheTildes()
    {
        WriteNote("Plan", "x ~~a~~ y\n");
        await using Connection connection = await ConnectAsync();

        JsonElement note = await JsonAsync(connection, "read_note", Args(("name", "Plan")));

        Assert.Equal("x ~~a~~ y\n", note.GetProperty("text").GetString());
    }

    // AC-5: stored and note todos like todos --json.
    [Fact]
    public async Task ListTodos_StoredAndNoteTodos()
    {
        AddTodo("call the bank", 12);
        WriteNote("Meeting", "# Meeting\n- GLATER send the slides due:2026-11-20\n");
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "list_todos");

        JsonElement[] todos = [.. answer.GetProperty("todos").EnumerateArray()];
        Assert.Equal(2, todos.Length);
        JsonElement stored = Assert.Single(todos, t => t.GetProperty("text").GetString() == "call the bank");
        Assert.Equal("2026-11-12", stored.GetProperty("due").GetString());
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("time").ValueKind);
        Assert.Equal(JsonValueKind.Null, stored.GetProperty("note").ValueKind);
        Assert.Equal("open", stored.GetProperty("status").GetString());
        Assert.Equal("normal", stored.GetProperty("priority").GetString());
        JsonElement fromNote = Assert.Single(todos, t => t.GetProperty("note").ValueKind == JsonValueKind.String);
        Assert.Equal("Meeting", fromNote.GetProperty("note").GetString());
        Assert.Contains("send the slides", fromNote.GetProperty("text").GetString());
        Assert.Equal("2026-11-20", fromNote.GetProperty("due").GetString());
        Assert.Equal(JsonValueKind.Null, fromNote.GetProperty("status").ValueKind);
        Assert.Empty(answer.GetProperty("errors").EnumerateArray());
    }

    // AC-5: an unreadable todos.json is one errors entry; the note todos still come.
    [Fact]
    public async Task ListTodos_BadTodosFile_ErrorAndTheRest()
    {
        File.WriteAllText(Path.Combine(root, "todos.json"), "{ not json");
        WriteNote("Meeting", "# Meeting\n- GLATER send the slides due:2026-11-20\n");
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "list_todos");

        Assert.Single(answer.GetProperty("todos").EnumerateArray());
        Assert.Equal(["Can't read todos.json."], Strings(answer.GetProperty("errors")));
    }

    // AC-5: today's appointments from calendar/*.ics and the feed's cache, for the fixed today.
    [Fact]
    public async Task TodayCalendar_FilesAndFeedCache()
    {
        WriteCalendar("a.ics", Calendar(
            Event("Standup", ":20261110T090000", "Room 1"),
            Event("Tomorrow", ":20261111T090000")));
        WriteFeedCache(Calendar(Event("From the feed", ":20261110T140000")));
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "today_calendar");

        Assert.Equal("2026-11-10", answer.GetProperty("today").GetString());
        JsonElement appointments = answer.GetProperty("appointments");
        Assert.Equal(["Standup", "From the feed"], Field(appointments, "title"));
        JsonElement standup = appointments[0];
        Assert.Equal("2026-11-10T09:00:00+01:00", standup.GetProperty("start").GetString());
        Assert.False(standup.GetProperty("allDay").GetBoolean());
        Assert.Equal("Room 1", standup.GetProperty("location").GetString());
        Assert.Equal(JsonValueKind.Null, appointments[1].GetProperty("location").ValueKind);
        Assert.Empty(answer.GetProperty("errors").EnumerateArray());
    }

    // 942 AC-3, AC-13: a feed cache whose parse throws something other than FormatException makes today_calendar
    // a normal answer with the calendar/ appointments and one fixed error, not a tool error.
    [Fact]
    public async Task TodayCalendar_FeedCacheParserError_ReportsUnreadable()
    {
        WriteCalendar("a.ics", Calendar(Event("Standup", ":20261110T090000")));
        WriteFeedCache(Calendar(Event("From the feed", ";TZID=Europe/Berlin:20261110T140000")));
        await using Connection connection = await ConnectAsync(
            findSystemZone: _ => throw new InvalidOperationException("secret detail"));

        JsonElement answer = await JsonAsync(connection, "today_calendar");

        Assert.Equal(["Standup"], Field(answer.GetProperty("appointments"), "title"));
        Assert.Equal(["Can't read a calendar file."], Strings(answer.GetProperty("errors")));
        Assert.DoesNotContain("secret detail", answer.GetRawText(), StringComparison.Ordinal);
    }

    // 942 AC-13: a feed cache without BEGIN:VCALENDAR (changed by hand) still adds no error.
    [Fact]
    public async Task TodayCalendar_FeedCacheNotCalendar_NoError()
    {
        WriteCalendar("a.ics", Calendar(Event("Standup", ":20261110T090000")));
        WriteFeedCache("BEGIN:VEVENT\r\nSUMMARY:x\r\nDTSTART:20261110T140000\r\nEND:VEVENT\r\n");
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "today_calendar");

        Assert.Equal(["Standup"], Field(answer.GetProperty("appointments"), "title"));
        Assert.Empty(answer.GetProperty("errors").EnumerateArray());
    }

    // AC-5: notes, todos, people, a meeting only in the feed cache and commits, like item --json.
    [Fact]
    public async Task WorkItem_AllParts_MeetingFromFeedCache()
    {
        WriteNote("Alpha", "#1234 with @[Anna]");
        AddTodo("call about #1234", 12);
        WriteFeedCache(Calendar(Event("Feed #1234", ":20261101T080000")));
        string repo = Path.Combine(parent, "repo");
        log.Set(repo, new LoggedCommit("0123456789abcdef", new DateOnly(2026, 11, 9), "Fix #1234"));
        new SettingsStore(root).SaveRepositories([repo]);
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "work_item", Args(("number", 1234)));

        Assert.Equal(1234, answer.GetProperty("item").GetInt32());
        Assert.Equal(["Alpha"], Strings(answer.GetProperty("notes")));
        Assert.Equal(["call about #1234"], Field(answer.GetProperty("todos"), "text"));
        Assert.Equal(["Anna"], Field(answer.GetProperty("people"), "name"));
        Assert.Equal(["Feed #1234"], Field(answer.GetProperty("meetings"), "title"));
        JsonElement commit = Assert.Single(answer.GetProperty("commits").EnumerateArray());
        Assert.Equal("0123456789abcdef", commit.GetProperty("hash").GetString());
        Assert.Equal("Fix #1234", commit.GetProperty("subject").GetString());
        Assert.Equal("2026-11-09", commit.GetProperty("date").GetString());
        Assert.Empty(answer.GetProperty("errors").EnumerateArray());

        JsonElement asText = await JsonAsync(connection, "work_item", Args(("number", "#1234")));
        Assert.Equal(1234, asText.GetProperty("item").GetInt32());
    }

    // AC-5: an unreadable context.db is null notes and people plus one errors entry; the rest still comes.
    [Fact]
    public async Task WorkItem_BadIndex_NullAndOneError()
    {
        WriteNote("Alpha", "#1234");
        AddTodo("call about #1234", 12);
        WriteCalendar("a.ics", Calendar(Event("Plan #1234", ":20261105T090000")));
        File.WriteAllText(Path.Combine(root, TagIndex.FileName), "not a database at all, not at all, really not");
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "work_item", Args(("number", 1234)));

        Assert.Equal(JsonValueKind.Null, answer.GetProperty("notes").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("people").ValueKind);
        Assert.Equal(JsonValueKind.Null, answer.GetProperty("commits").ValueKind);
        Assert.Equal(["call about #1234"], Field(answer.GetProperty("todos"), "text"));
        Assert.Equal(["Plan #1234"], Field(answer.GetProperty("meetings"), "title"));
        Assert.Equal(["Can't read context.db."], Strings(answer.GetProperty("errors")));
    }

    // AC-5: a number outside 1..999999999 or no number is a tool error.
    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(1_000_000_000)]
    public async Task WorkItem_BadNumber_FixedError(int number)
    {
        await using Connection connection = await ConnectAsync();

        Assert.Equal(
            "Type number as a work item number from 1 to 999999999.",
            await ErrorAsync(connection, "work_item", Args(("number", number))));
        Assert.Equal(
            "Type number as a work item number from 1 to 999999999.",
            await ErrorAsync(connection, "work_item", Args(("number", "abc"))));
        Assert.Equal(
            "Type number as a work item number from 1 to 999999999.", await ErrorAsync(connection, "work_item"));
    }

    // AC-6: nothing of a #private note, a #private line or its todo, or a sensitive note leaves any tool.
    [Fact]
    public async Task Private_NotesLinesAndTodos_NeverLeave()
    {
        WriteNote("Hidden", "# Hidden\n#private\nzebrasecret #42 with @[Anna]\n- GLATER hiddentodo due:2026-11-10\n");
        // TagParser.Parse skips fenced lines, so Mixed is no private note; its fenced #private lines still are.
        WriteNote("Mixed", "# Mixed\nzebra open #42 with @[Bob]\n- GLATER visible chore due:2026-11-20\n```\n"
            + "zebralinesecret #42 @[Anna] #private\n- GLATER linetodosecret #private due:2026-11-10\n```\n");
        // One #private line outside a fence makes the whole note private (AC-6's rule).
        WriteNote("Third", "# Third\nzebrathird #42 @[Carl] #private\nnothing else here\n");
        // Not private either; its only search match, #42 and mention are on a fenced #private line, so it is dropped.
        WriteNote("Fenced", "# Fenced\n```\nfencesecret zebra #42 @[Dora] #private\n```\n");
        File.WriteAllText(Path.Combine(root, "Sealed.ctxs"), "{\"v\":1,\"text\":\"c2VhbGVk\"}");
        AddTodo("storedsecret #42 #private", 10);
        AddTodo("stored open #42", 10);
        WriteCalendar("a.ics", Calendar(Event("Daily", ":20261110T090000")));
        await using Connection connection = await ConnectAsync();

        List<string> outputs = [];
        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "zebra")));
        outputs.Add(search.GetRawText());
        JsonElement itemSearch = await JsonAsync(connection, "search_notes", Args(("query", "#42")));
        outputs.Add(itemSearch.GetRawText());
        JsonElement mixed = await JsonAsync(connection, "read_note", Args(("name", "Mixed")));
        outputs.Add(mixed.GetRawText());
        outputs.Add(await ErrorAsync(connection, "read_note", Args(("name", "Hidden"))));
        JsonElement todos = await JsonAsync(connection, "list_todos");
        outputs.Add(todos.GetRawText());
        outputs.Add((await JsonAsync(connection, "today_calendar")).GetRawText());
        JsonElement item = await JsonAsync(connection, "work_item", Args(("number", 42)));
        outputs.Add(item.GetRawText());

        string[] markers =
        [
            "Hidden", "zebrasecret", "hiddentodo", "zebralinesecret", "linetodosecret", "fencesecret", "Third",
            "zebrathird", "Carl", "Anna", "Fenced", "Dora", "Sealed", "storedsecret", "private",
        ];
        foreach (string output in outputs)
        {
            foreach (string marker in markers)
            {
                Assert.DoesNotContain(marker, output, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Equal(["Mixed"], Field(search.GetProperty("results"), "note"));
        Assert.Equal(["zebra open #42 with @[Bob]"], Field(search.GetProperty("results"), "text"));
        Assert.Equal(["Mixed"], Field(itemSearch.GetProperty("results"), "note"));
        Assert.Equal(
            "# Mixed\nzebra open #42 with @[Bob]\n- GLATER visible chore due:2026-11-20\n```\n```\n",
            mixed.GetProperty("text").GetString());
        string[] todoTexts = Field(todos.GetProperty("todos"), "text");
        Assert.Equal(2, todoTexts.Length);
        Assert.Contains("stored open #42", todoTexts);
        Assert.Contains(todoTexts, t => t.Contains("visible chore", StringComparison.Ordinal));
        Assert.Equal(["Mixed"], Strings(item.GetProperty("notes")));
        Assert.Equal(["Bob"], Field(item.GetProperty("people"), "name"));
        Assert.Equal(["stored open #42"], Field(item.GetProperty("todos"), "text"));
        Assert.Equal("No such note.", await ErrorAsync(connection, "read_note", Args(("name", "Hidden"))));
    }

    // AC-6: a mention of a private person page (by alias too) is shown as written, never as the page's title.
    [Fact]
    public async Task WorkItem_PrivatePersonPage_KeepsTheSpelling()
    {
        WriteNote("people", "# people");
        WriteNote("people/Anna Schmidt", "# Anna Schmidt\naliases:: AS\n#private\n");
        WriteNote("people/Bob Meier", "# Bob Meier\naliases:: BM\n");
        WriteNote("Alpha", "#1234 with @[AS] and @[BM]");
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "work_item", Args(("number", 1234)));

        Assert.Equal(["AS", "Bob Meier"], Field(answer.GetProperty("people"), "name"));
        Assert.DoesNotContain("Schmidt", answer.GetRawText(), StringComparison.Ordinal);
    }

    // Job 933 AC-1, AC-2, AC-7, AC-8: a subpage of a private note and a [[link]] to it never give its name to any tool;
    // the link is replaced and the rest of each line, and its number, stay.
    [Fact]
    public async Task PrivateSubpagesAndLinks_NeverLeaveAnyTool()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Hidden/Child", "# Child\nzebra childline #42 with @[Anna]\n- GLATER childtodo due:2026-11-10\n");
        WriteNote("Public", "# Public\nsee [[Hidden]] for zebra #42\n");
        AddTodo("call [[Hidden]] #42", 10);
        WriteCalendar("a.ics", Calendar(Event("Daily", ":20261110T090000")));
        await using Connection connection = await ConnectAsync();

        List<string> outputs = [];
        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "zebra")));
        outputs.Add(search.GetRawText());
        JsonElement itemSearch = await JsonAsync(connection, "search_notes", Args(("query", "#42")));
        outputs.Add(itemSearch.GetRawText());
        // The answer echoes the client's own query, so only its results are checked.
        JsonElement nameSearch = await JsonAsync(connection, "search_notes", Args(("query", "Hidden")));
        outputs.Add(nameSearch.GetProperty("results").GetRawText());
        JsonElement read = await JsonAsync(connection, "read_note", Args(("name", "Public")));
        outputs.Add(read.GetRawText());
        outputs.Add(await ErrorAsync(connection, "read_note", Args(("name", "Hidden"))));
        outputs.Add(await ErrorAsync(connection, "read_note", Args(("name", "Hidden/Child"))));
        JsonElement todos = await JsonAsync(connection, "list_todos");
        outputs.Add(todos.GetRawText());
        outputs.Add((await JsonAsync(connection, "today_calendar")).GetRawText());
        JsonElement item = await JsonAsync(connection, "work_item", Args(("number", 42)));
        outputs.Add(item.GetRawText());

        foreach (string output in outputs)
        {
            foreach (string marker in new[] { "Hidden", "Child", "childline", "childtodo", "Anna" })
            {
                Assert.DoesNotContain(marker, output, StringComparison.OrdinalIgnoreCase);
            }
        }

        Assert.Equal("# Public\nsee [[private note]] for zebra #42\n", read.GetProperty("text").GetString());
        JsonElement hit = Assert.Single(search.GetProperty("results").EnumerateArray());
        Assert.Equal("Public", hit.GetProperty("note").GetString());
        Assert.Equal(2, hit.GetProperty("line").GetInt32());
        Assert.Equal("see [[private note]] for zebra #42", hit.GetProperty("text").GetString());
        Assert.Equal(["Public"], Field(itemSearch.GetProperty("results"), "note"));
        Assert.Empty(nameSearch.GetProperty("results").EnumerateArray());
        Assert.Equal(["call [[private note]] #42"], Field(todos.GetProperty("todos"), "text"));
        Assert.Equal(["Public"], Strings(item.GetProperty("notes")));
        Assert.Equal(["call [[private note]] #42"], Field(item.GetProperty("todos"), "text"));
    }

    // Job 933 AC-3: a link to a public note and a link to no note come back as written; only the private one changes.
    [Fact]
    public async Task Links_ToPublicAndMissingNotes_StayAsWritten()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Open", "# Open\n");
        WriteNote("Public", "# Public\n[[Open]] and [[Nowhere]] and [[Hidden]]\n");
        await using Connection connection = await ConnectAsync();

        JsonElement read = await JsonAsync(connection, "read_note", Args(("name", "Public")));
        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "Nowhere")));

        Assert.Equal(
            "# Public\n[[Open]] and [[Nowhere]] and [[private note]]\n", read.GetProperty("text").GetString());
        Assert.Equal(
            ["[[Open]] and [[Nowhere]] and [[private note]]"], Field(search.GetProperty("results"), "text"));
    }

    // Job 933 AC-5: a subpage at any depth under a private note is private for every tool; a note whose name only
    // starts the same, and a subpage of a public note, stay public.
    [Fact]
    public async Task Subpages_AtAnyDepth_ArePrivate()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Hidden/Child", "# Child\nzebra one #42 @[Anna]\n- GLATER childtodo due:2026-11-10\n");
        WriteNote("Hidden/Child/Grand", "# Grand\nzebra two #42 @[Bea]\n- GLATER grandtodo due:2026-11-10\n");
        WriteNote("Hiddenness", "# Hiddenness\nzebra three #42 @[Carl]\n- GLATER nesstodo due:2026-11-10\n");
        WriteNote("Open", "# Open\n");
        WriteNote("Open/Child", "# Child\nzebra four #42 @[Dora]\n- GLATER opentodo due:2026-11-10\n");
        await using Connection connection = await ConnectAsync();

        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "zebra")));
        JsonElement itemSearch = await JsonAsync(connection, "search_notes", Args(("query", "#42")));
        JsonElement todos = await JsonAsync(connection, "list_todos");
        JsonElement item = await JsonAsync(connection, "work_item", Args(("number", 42)));

        Assert.Equal(["Hiddenness", "Open/Child"], Field(search.GetProperty("results"), "note"));
        Assert.Equal(["Hiddenness", "Open/Child"], Field(itemSearch.GetProperty("results"), "note"));
        Assert.Equal("No such note.", await ErrorAsync(connection, "read_note", Args(("name", "Hidden/Child"))));
        Assert.Equal(
            "No such note.", await ErrorAsync(connection, "read_note", Args(("name", "Hidden/Child/Grand"))));
        Assert.Equal(
            "Hiddenness", (await JsonAsync(connection, "read_note", Args(("name", "Hiddenness")))).GetProperty("name").GetString());
        Assert.Equal(
            "Open/Child", (await JsonAsync(connection, "read_note", Args(("name", "Open/Child")))).GetProperty("name").GetString());
        string[] todoTexts = Field(todos.GetProperty("todos"), "text");
        Assert.Equal(2, todoTexts.Length);
        Assert.Contains(todoTexts, t => t.Contains("nesstodo", StringComparison.Ordinal));
        Assert.Contains(todoTexts, t => t.Contains("opentodo", StringComparison.Ordinal));
        Assert.Equal(["Hiddenness", "Open/Child"], Strings(item.GetProperty("notes")));
        Assert.Equal(["Carl", "Dora"], Field(item.GetProperty("people"), "name"));
        foreach (string output in new[] { search.GetRawText(), todos.GetRawText(), item.GetRawText() })
        {
            foreach (string marker in new[] { "Hidden/", "childtodo", "grandtodo", "Anna", "Bea" })
            {
                Assert.DoesNotContain(marker, output, StringComparison.Ordinal);
            }
        }
    }

    // Job 933 AC-7: a stored todo and a note todo holding [[Hidden]] keep their text, with the link replaced.
    [Fact]
    public async Task Todos_WithPrivateLinks_AreReplaced()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Public", "# Public\n- GLATER ask [[Hidden]] about #42 due:2026-11-10\n");
        AddTodo("call [[Hidden|Label]] #42 soon", 10);
        await using Connection connection = await ConnectAsync();

        JsonElement todos = await JsonAsync(connection, "list_todos");
        JsonElement item = await JsonAsync(connection, "work_item", Args(("number", 42)));

        string[] texts = Field(todos.GetProperty("todos"), "text");
        Assert.Equal(2, texts.Length);
        Assert.Contains("call [[private note]] #42 soon", texts);
        Assert.Contains(texts, t => t.StartsWith("ask [[private note]] about #42", StringComparison.Ordinal));
        Assert.Equal(["call [[private note]] #42 soon"], Field(item.GetProperty("todos"), "text"));
        Assert.DoesNotContain("Hidden", todos.GetRawText() + item.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    // Job 933 AC-8: the name of a private note found only in a link and in private notes gives no search result.
    [Fact]
    public async Task Search_PrivateNameOnlyInLinks_FindsNothing()
    {
        WriteNote("Hidden", "# Hidden\n#private\nHidden text\n");
        WriteNote("Hidden/Child", "# Child\nmore about Hidden\n");
        WriteNote("Public", "# Public\nsee [[Hidden]] and [[Hidden#Intro]]\n");
        await using Connection connection = await ConnectAsync();

        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "Hidden")));

        Assert.Empty(search.GetProperty("results").EnumerateArray());
    }

    // Job 1115 AC-2, AC-3, AC-10: a link to a missing note under a private one is replaced in every tool's note and
    // todo text; one under a public note stays, and no note changes.
    [Fact]
    public async Task Links_ToMissingNotesUnderPrivate_AreReplaced()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Open", "# Open\n");
        WriteNote("Public", "# Public\nzebra [[Hidden/Missing]] and [[Open/Missing]]\n");
        WriteNote("Tasks", "# Tasks\n- GLATER ask [[Hidden/Missing]] and [[Open/Missing]] due:2026-11-10\n");
        AddTodo("call [[Hidden/Missing]] and [[Open/Missing]] #42", 10);
        IReadOnlyList<string> before = NoteAndCalendarFiles.Snapshot(root);
        await using Connection connection = await ConnectAsync();

        JsonElement read = await JsonAsync(connection, "read_note", Args(("name", "Public")));
        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "zebra")));
        JsonElement todos = await JsonAsync(connection, "list_todos");
        JsonElement item = await JsonAsync(connection, "work_item", Args(("number", 42)));

        Assert.Equal(
            "# Public\nzebra [[private note]] and [[Open/Missing]]\n", read.GetProperty("text").GetString());
        Assert.Equal(
            ["zebra [[private note]] and [[Open/Missing]]"], Field(search.GetProperty("results"), "text"));
        string[] texts = Field(todos.GetProperty("todos"), "text");
        Assert.Equal(2, texts.Length);
        Assert.Contains("call [[private note]] and [[Open/Missing]] #42", texts);
        Assert.Contains(
            texts, t => t.StartsWith("ask [[private note]] and [[Open/Missing]]", StringComparison.Ordinal));
        Assert.Equal(
            ["call [[private note]] and [[Open/Missing]] #42"], Field(item.GetProperty("todos"), "text"));
        foreach (JsonElement answer in new[] { read, search, todos, item })
        {
            Assert.DoesNotContain("Hidden", answer.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(before, NoteAndCalendarFiles.Snapshot(root));
    }

    // Job 1115 AC-8: a word that stands only in a link to a missing note under a private one gives no search hit.
    [Fact]
    public async Task Search_WordOnlyInMissingLinkUnderPrivate_FindsNothing()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteNote("Open", "# Open\n");
        WriteNote("Public", "# Public\nsee [[Hidden/Missing]]\n");
        WriteNote("Shown", "# Shown\nsee [[Open/Missing]]\n");
        await using Connection connection = await ConnectAsync();

        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "Missing")));

        Assert.Equal(["Shown"], Field(search.GetProperty("results"), "note"));
    }

    // Job 933 AC-9: a person page under a private note gives no name: its mention is shown as written.
    [Fact]
    public async Task WorkItem_PersonPageUnderPrivateNote_KeepsTheSpelling()
    {
        WriteNote("people", "# people\n#private\n");
        WriteNote("people/Anna Schmidt", "# Anna Schmidt\naliases:: AS\n");
        WriteNote("Alpha", "#1234 with @[AS]");
        await using Connection connection = await ConnectAsync();

        JsonElement answer = await JsonAsync(connection, "work_item", Args(("number", 1234)));

        Assert.Equal(["AS"], Field(answer.GetProperty("people"), "name"));
        Assert.DoesNotContain("Schmidt", answer.GetRawText(), StringComparison.Ordinal);
    }

    // Job 933 AC-11: calendar titles stay as written, a [[link]] to a private note too.
    [Fact]
    public async Task Calendar_LinkToPrivateNote_StaysAsWritten()
    {
        WriteNote("Hidden", "# Hidden\n#private\n");
        WriteCalendar("a.ics", Calendar(Event("Meet [[Hidden]]", ":20261110T090000")));
        await using Connection connection = await ConnectAsync();

        JsonElement calendar = await JsonAsync(connection, "today_calendar");

        Assert.Equal(["Meet [[Hidden]]"], Field(calendar.GetProperty("appointments"), "title"));
    }

    // AC-6: an appointment with #private in its title or location is left out of the calendar and the meetings.
    [Fact]
    public async Task Calendar_PrivateAppointments_LeftOut()
    {
        WriteCalendar("a.ics", Calendar(
            Event("Standup #1234", ":20261110T090000"),
            Event("Doctorsecret #private #1234", ":20261110T110000"),
            Event("Lunch #1234", ":20261110T120000", "Placesecret #private")));
        await using Connection connection = await ConnectAsync();

        JsonElement calendar = await JsonAsync(connection, "today_calendar");
        JsonElement item = await JsonAsync(connection, "work_item", Args(("number", 1234)));

        Assert.Equal(["Standup #1234"], Field(calendar.GetProperty("appointments"), "title"));
        Assert.Equal(["Standup #1234"], Field(item.GetProperty("meetings"), "title"));
        foreach (string output in new[] { calendar.GetRawText(), item.GetRawText() })
        {
            Assert.DoesNotContain("secret", output, StringComparison.Ordinal);
        }
    }

    // AC-7: every tool leaves every file but context.db byte for byte as it was; no new file.
    [Fact]
    public async Task AllTools_WriteNothingButTheIndex()
    {
        WriteNote("Plan", "# Plan\nBudget #1234 @[Anna]\n- GLATER send it due:2026-11-20\n");
        WriteNote("journals/2026_11_09", "- yesterday");
        AddTodo("call #1234", 12);
        WriteCalendar("a.ics", Calendar(Event("Standup #1234", ":20261110T090000")));
        WriteFeedCache(Calendar(Event("Feed #1234", ":20261110T140000")));
        File.WriteAllText(Path.Combine(root, "Sealed.ctxs"), "{\"v\":1,\"text\":\"c2VhbGVk\"}");
        string repo = Path.Combine(parent, "repo");
        new SettingsStore(root).SaveRepositories([repo]);
        Dictionary<string, string> before = Hashes();
        await using Connection connection = await ConnectAsync();

        await JsonAsync(connection, "search_notes", Args(("query", "budget")));
        await JsonAsync(connection, "read_note", Args(("name", "Plan")));
        await JsonAsync(connection, "list_todos");
        await JsonAsync(connection, "today_calendar");
        await JsonAsync(connection, "work_item", Args(("number", 1234)));
        await ErrorAsync(connection, "read_note", Args(("name", "Missing")));

        Assert.Equal(before, Hashes());
    }

    // Every file under the data folder but the index (and its journal), relative name to SHA-256.
    private Dictionary<string, string> Hashes() =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => !Path.GetFileName(f).StartsWith(TagIndex.FileName, StringComparison.Ordinal))
            .ToDictionary(
                f => Path.GetRelativePath(root, f).Replace('\\', '/'),
                f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))),
                StringComparer.Ordinal);

    // AC-8: control characters come back as U+FFFD; names and titles on one line.
    [Fact]
    public async Task ControlCharacters_AreCleaned()
    {
        WriteNote("Plan", "# Plan\nbudget \u001b[31mred\u0007 here\n");
        WriteCalendar("a.ics", Calendar(Event("Stand\u001bup", ":20261110T090000")));
        await using Connection connection = await ConnectAsync();

        JsonElement note = await JsonAsync(connection, "read_note", Args(("name", "Plan")));
        Assert.Equal("# Plan\nbudget �[31mred� here\n", note.GetProperty("text").GetString());
        JsonElement search = await JsonAsync(connection, "search_notes", Args(("query", "budget")));
        Assert.Equal(["budget �[31mred� here"], Field(search.GetProperty("results"), "text"));
        JsonElement calendar = await JsonAsync(connection, "today_calendar");
        Assert.Equal(["Stand�up"], Field(calendar.GetProperty("appointments"), "title"));
    }

    // AC-8: the server's files name no network type and no console; the app's only package is the MCP SDK.
    [Fact]
    public void Source_NoNetworkNoConsole_OnlyTheSdkPackage()
    {
        string source = Path.Combine(RepoRoot(), "src", "Context");
        foreach (string file in new[] { "ContextMcpServer.cs", "StdioMcpHost.cs", "IMcpHost.cs" })
        {
            string text = File.ReadAllText(Path.Combine(source, file));
            foreach (string banned in new[]
                { "HttpClient", "HttpMessageHandler", "Socket", "TcpListener", "HttpListener", "Console." })
            {
                Assert.False(text.Contains(banned, StringComparison.Ordinal), $"{file} names {banned}");
            }
        }

        string project = File.ReadAllText(Path.Combine(source, "Context.csproj"));
        string[] packages =
        [
            .. System.Text.RegularExpressions.Regex.Matches(project, "<PackageReference Include=\"([^\"]+)\"")
                .Select(m => m.Groups[1].Value),
        ];
        Assert.Equal(["ModelContextProtocol.Core"], packages);
    }

    private static string RepoRoot()
    {
        DirectoryInfo? folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CLAUDE.md")))
        {
            folder = folder.Parent;
        }

        return Assert.IsType<DirectoryInfo>(folder).FullName;
    }

    // AC-9: the tools read the root given at start; a graph argument changes nothing.
    [Fact]
    public async Task GraphArgument_IsIgnored()
    {
        string other = Path.Combine(parent, "Other");
        Directory.CreateDirectory(other);
        WriteNote("Start", "zebra in the start graph");
        WriteNote("Elsewhere", "zebra in the other graph", other);
        await using Connection connection = await ConnectAsync();

        JsonElement found = await JsonAsync(
            connection, "search_notes", Args(("query", "zebra"), ("graph", "other")));
        Assert.Equal(["Start"], Field(found.GetProperty("results"), "note"));
        Assert.Equal(
            "No such note.",
            await ErrorAsync(connection, "read_note", Args(("name", "Elsewhere"), ("graph", "other"))));
    }

    // AC-10: when the client's output ends, RunAsync completes with 0.
    [Fact]
    public async Task InputClosed_RunAsyncReturnsZero()
    {
        Connection connection = await ConnectAsync();
        await connection.Client.ListToolsAsync().AsTask().WaitAsync(Wait);

        await connection.ToServer.Writer.CompleteAsync();

        Assert.Equal(0, await connection.Server.WaitAsync(Wait));
        await connection.Client.DisposeAsync();
    }

    // AC-10: StdioMcpHost.Serve returns 0 once its input has ended.
    [Fact]
    public async Task StdioHost_EmptyInput_ReturnsZero()
    {
        using MemoryStream input = new MemoryStream();
        using MemoryStream output = new MemoryStream();
        StdioMcpHost host = new StdioMcpHost(input, output, () => Today, Zone, log);

        int code = await Task.Run(() => host.Serve(root)).WaitAsync(Wait);

        Assert.Equal(0, code);
        Assert.Equal(0, output.Length);
    }
}
