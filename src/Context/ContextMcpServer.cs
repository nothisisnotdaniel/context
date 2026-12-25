using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Context;

/// <summary>
/// The read-only MCP server of <c>context mcp</c> (job 668): five tools over one graph's data folder, served over the
/// given streams with the official C# SDK (<c>ModelContextProtocol.Core</c>). It never writes a data file (the index
/// sync writes only <c>context.db</c>), never downloads (the calendar feed is read from its cache only), never returns
/// anything of a <c>#private</c> note (or a subpage of one), a <c>#private</c> line or a sensitive note
/// (<see cref="PrivateText"/>; a link to a private note is <see cref="PrivateText.LinkPlaceholder"/>), and
/// cleans every text with <see cref="SafeText.Clean"/>. A tool error is a fixed text, never an exception message or a
/// path. Only protocol messages reach the output stream.
/// </summary>
internal sealed class ContextMcpServer
{
    /// <summary>The server name the client sees in <c>initialize</c>.</summary>
    public const string ServerName = "context";

    /// <summary>The most hits <c>search_notes</c> returns.</summary>
    public const int MaxSearchResults = 50;

    /// <summary>The highest work item number <c>work_item</c> takes.</summary>
    public const int MaxItem = 999_999_999;

    internal const string SearchNotes = "search_notes";
    internal const string ReadNote = "read_note";
    internal const string ListTodos = "list_todos";
    internal const string TodayCalendar = "today_calendar";
    internal const string WorkItem = "work_item";

    internal const string NoSuchNote = "No such note.";
    internal const string DateForm = "Type from and to as yyyy-MM-dd.";
    internal const string ItemForm = "Type number as a work item number from 1 to 999999999.";
    internal const string IndexUnreadable = "Can't read context.db.";
    internal const string TodosUnreadable = "Can't read todos.json.";
    internal const string ArchiveUnreadable = "Can't read todos-archive.json.";
    internal const string SettingsUnreadable = "Can't read settings.json.";
    internal const string CalendarUnreadable = "Can't read a calendar file.";
    internal const string GitMissing = "Can't run git.";
    internal const string UnknownTool = "No such tool.";
    internal const string Failed = "Something went wrong. Nothing was read.";

    private const string DateFormat = "yyyy-MM-dd";

    // Letters of every script stay readable; controls, quotes and HTML-sensitive characters are still escaped.
    private static readonly JsonWriterOptions WriterOptions = new JsonWriterOptions
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };

    private readonly Stream input;
    private readonly Stream output;
    private readonly string root;
    private readonly DateOnly today;
    private readonly TimeZoneInfo zone;
    private readonly ICommitLog commitLog;
    private readonly Func<string, TimeZoneInfo>? findSystemZone;

    /// <param name="input">The client's messages (stdin in <c>context mcp</c>).</param>
    /// <param name="output">Where protocol messages go (stdout in <c>context mcp</c>); nothing else is written there.</param>
    /// <param name="root">The graph's data folder, resolved once at start; no tool argument changes it.</param>
    /// <param name="today">The day <c>today_calendar</c> shows.</param>
    /// <param name="zone">The calendar's zone.</param>
    /// <param name="commitLog">Reads the commits of <c>work_item</c>.</param>
    /// <param name="findSystemZone">
    /// The raw zone lookup for the feed cache parse in <c>today_calendar</c>;
    /// <see cref="TimeZoneInfo.FindSystemTimeZoneById"/> if null (a test seam).
    /// </param>
    public ContextMcpServer(
        Stream input,
        Stream output,
        string root,
        DateOnly today,
        TimeZoneInfo zone,
        ICommitLog commitLog,
        Func<string, TimeZoneInfo>? findSystemZone = null)
    {
        this.findSystemZone = findSystemZone;
        this.input = input;
        this.output = output;
        this.root = root;
        this.today = today;
        this.zone = zone;
        this.commitLog = commitLog;
    }

    /// <summary>Serves until the input stream ends (or <paramref name="cancel"/> fires), then returns 0.</summary>
    public async Task<int> RunAsync(CancellationToken cancel)
    {
        McpServerOptions options = new McpServerOptions
        {
            ServerInfo = new Implementation { Name = ServerName, Version = AppVersion.Current },
            Handlers = new McpServerHandlers
            {
                ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult { Tools = Tools() }),
                CallToolHandler = (request, _) => ValueTask.FromResult(Call(request.Params)),
            },
        };
        StreamServerTransport transport = new StreamServerTransport(input, output, ServerName);
        await using McpServer server = McpServer.Create(transport, options);
        try
        {
            await server.RunAsync(cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Stopped from outside: the same clean end as a closed input.
        }

        return Cli.ExitOk;
    }

    /// <summary>The five tools, each read only, with their input schemas.</summary>
    internal static List<Tool> Tools() =>
    [
        Tool(
            SearchNotes,
            "Search the notes for a text (3 to 200 characters) or a work item reference such as #1234; optionally only "
                + "notes changed from/to a day (yyyy-MM-dd). Returns each note's first matching line.",
            """{"type":"object","properties":{"query":{"type":"string"},"from":{"type":"string","description":"yyyy-MM-dd"},"to":{"type":"string","description":"yyyy-MM-dd"}},"required":["query"]}"""),
        Tool(
            ReadNote,
            "Read one note by its name, as listed in search results.",
            """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}"""),
        Tool(
            ListTodos,
            "List the open todos: due date, time, text, the note of a note todo, status and priority.",
            """{"type":"object","properties":{}}"""),
        Tool(
            TodayCalendar,
            "List today's appointments: start, end, all day, title and location.",
            """{"type":"object","properties":{}}"""),
        Tool(
            WorkItem,
            "Everything that mentions a work item: notes, todos, people, meetings and commits.",
            """{"type":"object","properties":{"number":{"type":"integer","minimum":1,"maximum":999999999}},"required":["number"]}"""),
    ];

    private static Tool Tool(string name, string description, string schema)
    {
        using JsonDocument document = JsonDocument.Parse(schema);
        return new Tool
        {
            Name = name,
            Description = description,
            InputSchema = document.RootElement.Clone(),
            Annotations = new ToolAnnotations
            {
                ReadOnlyHint = true,
                DestructiveHint = false,
                IdempotentHint = true,
                OpenWorldHint = false,
            },
        };
    }

    // Runs one tool. Never throws: anything unexpected is one fixed error text.
    private CallToolResult Call(CallToolRequestParams? request)
    {
        IDictionary<string, JsonElement> arguments = request?.Arguments ?? new Dictionary<string, JsonElement>();
        try
        {
            return request?.Name switch
            {
                SearchNotes => Search(arguments),
                ReadNote => Read(arguments),
                ListTodos => Todos(),
                TodayCalendar => Calendar(),
                WorkItem => Item(arguments),
                _ => Error(UnknownTool),
            };
        }
        catch (Exception)
        {
            // Never an exception message: it could hold note text or a path.
            return Error(Failed);
        }
    }

    private CallToolResult Search(IDictionary<string, JsonElement> arguments)
    {
        string query = Text(arguments, "query") ?? string.Empty;
        if (!TryDate(arguments, "from", out DateOnly? from) || !TryDate(arguments, "to", out DateOnly? to)
            || (from is { } start && to is { } stop && start > stop))
        {
            return Error(DateForm);
        }

        SearchView view = SearchView.Build(
            new TagIndex(root), new NoteStore(root), query, from, to, zone, leaveOutPrivate: true);
        switch (view.Kind)
        {
            case SearchViewKind.InvalidRange:
                return Error(DateForm);
            case SearchViewKind.TooShort:
                return Error($"Type at least {SearchView.MinQueryLength} characters to search.");
            case SearchViewKind.TooLong:
                return Error($"Search text can be at most {SearchView.MaxQueryLength} characters.");
            case SearchViewKind.IndexUnreadable:
                return Error(IndexUnreadable);
            default:
                return Result(w =>
                {
                    w.WriteString("query", OneLine(view.Query));
                    w.WriteStartArray("results");
                    foreach (SearchHit hit in view.Hits.Take(MaxSearchResults))
                    {
                        w.WriteStartObject();
                        w.WriteString("note", OneLine(hit.Note));
                        w.WriteNumber("line", hit.LineNumber);
                        w.WriteString("text", OneLine(hit.Line));
                        w.WriteEndObject();
                    }

                    w.WriteEndArray();
                });
        }
    }

    private CallToolResult Read(IDictionary<string, JsonElement> arguments)
    {
        string name = Text(arguments, "name") ?? string.Empty;
        if (name.Trim().Length == 0)
        {
            return Error(NoSuchNote);
        }

        NoteStore store = new NoteStore(root);
        Note? note;
        IReadOnlyList<NoteInfo> listed;
        try
        {
            // Matched against the listed plain notes only (like note show): a sensitive note is never listed there.
            if (!store.TryOpen(name, out note) || note is null)
            {
                return Error(NoSuchNote);
            }

            listed = store.List();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The same text too: whether the note is private is only known after the read.
            return Error(NoSuchNote);
        }

        // Job 933: the notes above it and the notes its links name are checked from their own text (no context.db
        // needed); one that can't be read counts as private.
        Func<string, bool> tagged = PrivateText.TaggedInStore(store, listed);
        bool IsPrivateName(string noteName) => PrivateText.IsPrivateName(noteName, tagged);
        if (PrivateText.IsPrivateNote(note.Text) || IsPrivateName(note.Name))
        {
            // The same text as an unknown name, so the answer doesn't tell a private note exists.
            return Error(NoSuchNote);
        }

        string text = SafeText.Clean(PrivateText.ReplaceLinks(
            PrivateText.LeaveOutLines(note.Text), new NameLookup(listed.Select(n => n.Name)), IsPrivateName));
        return Result(w =>
        {
            w.WriteString("name", OneLine(note.Name));
            w.WriteString("text", text);
        });
    }

    private CallToolResult Todos()
    {
        NoteStore notes = new NoteStore(root);
        TagIndex index = new TagIndex(root);
        List<string> errors = [];
        IReadOnlyList<TodoItem> stored;
        try
        {
            stored = NewTodoStore().List().Where(t => !PrivateText.HasPrivateLine(t.Text)).ToList();
        }
        catch (Exception ex) when (ex is TodoStoreException or IOException or UnauthorizedAccessException)
        {
            stored = [];
            errors.Add(TodosUnreadable);
        }

        IReadOnlyList<NoteTodo> noteTodos;
        HashSet<string>? privateNotes = null;
        try
        {
            IReadOnlyList<NoteTodo> loaded = NoteTodos.Load(notes, index);
            HashSet<string> found = loaded.Count == 0 && !Directory.Exists(root)
                ? []
                : new HashSet<string>(index.NotesWithTag(PrivateText.Tag), StringComparer.Ordinal);
            privateNotes = found;
            noteTodos = loaded
                .Where(t => !PrivateText.IsPrivateName(t.Note, found)
                    && !PrivateText.HasPrivateLine(t.Raw)
                    && !PrivateText.HasPrivateLine(t.Text))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            noteTodos = [];
            errors.Add(IndexUnreadable);
        }

        // Job 933: links to private notes in the todo texts are replaced. Without context.db the notes' own text
        // tells which are private; when the notes can't be listed, every link is replaced.
        NameLookup? names = null;
        Func<string, bool> isPrivateName = _ => true;
        try
        {
            IReadOnlyList<NoteInfo> listed = notes.List();
            names = new NameLookup(listed.Select(n => n.Name));
            Func<string, bool> tagged = privateNotes is { } set ? set.Contains : PrivateText.TaggedInStore(notes, listed);
            isPrivateName = name => PrivateText.IsPrivateName(name, tagged);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            names = null;
        }

        IReadOnlyList<TodoEntry> entries = NoteTodos.Merge(stored, noteTodos);
        return Result(w =>
        {
            w.WriteStartArray("todos");
            foreach (TodoEntry entry in entries)
            {
                w.WriteStartObject();
                WriteDate(w, "due", entry.Due);
                CliJson.WriteTime(w, "time", entry.Stored?.Time);
                w.WriteString("text", OneLine(PrivateText.ReplaceLinks(entry.Text, names, isPrivateName)));
                WriteText(w, "note", entry.Note?.Note);
                if (entry.Stored is { } todo)
                {
                    w.WriteString("status", todo.Active ? "active" : "open");
                    w.WriteString("priority", todo.Priority?.Stored() ?? "normal");
                }
                else
                {
                    w.WriteNull("status");
                    w.WriteNull("priority");
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            Errors(w, errors);
        });
    }

    private CallToolResult Calendar()
    {
        CalendarStore calendar = new CalendarStore(root, zone);
        IReadOnlyList<Appointment> feed = [];
        bool feedUnreadable = false;
        if (CalendarStore.ReadText(Path.Combine(root, CalendarFeed.CacheFileName)) is { } cached)
        {
            try
            {
                feed = IcsParser.Parse(cached, zone, today, findSystemZone);
            }
            catch (FormatException)
            {
                // The feed only caches text that parsed; a cache changed by hand adds nothing.
            }
            catch (Exception e) when (ParserFailure.IsRecoverable(e))
            {
                // Any other parser error: the calendar/ appointments still count, and the answer says one
                // calendar can't be read (a fixed text, never the exception's message).
                feedUnreadable = true;
            }
        }

        CalendarDay day = calendar.Day(today, feed);
        List<string> errors = day.Unreadable.Count > 0 || feedUnreadable ? [CalendarUnreadable] : [];
        return Result(w =>
        {
            w.WriteString("today", Date(today));
            w.WriteStartArray("appointments");
            foreach (Appointment appointment in day.Appointments.Where(IsPublic))
            {
                WriteAppointment(w, appointment);
            }

            w.WriteEndArray();
            Errors(w, errors);
        });
    }

    private CallToolResult Item(IDictionary<string, JsonElement> arguments)
    {
        if (!TryItem(arguments, out int item))
        {
            return Error(ItemForm);
        }

        List<string> errors = [];
        IReadOnlyList<string> repositories;
        try
        {
            repositories = new SettingsStore(root).ReadRepositories();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            repositories = [];
            errors.Add(SettingsUnreadable);
        }

        string? feedCache = CalendarStore.ReadText(Path.Combine(root, CalendarFeed.CacheFileName));
        WorkItemView view = WorkItemView.Build(
            new TagIndex(root),
            new NoteStore(root),
            NewTodoStore(),
            new CalendarStore(root, zone),
            feedCache,
            repositories,
            commitLog,
            item,
            leaveOutPrivate: true);
        if (view.IndexUnreadable)
        {
            errors.Add(IndexUnreadable);
        }

        if (view.TodosUnreadable)
        {
            errors.Add(TodosUnreadable);
        }

        if (view.ArchiveUnreadable)
        {
            errors.Add(ArchiveUnreadable);
        }

        if (view.CommitsKind == WorkItemCommitsKind.GitMissing)
        {
            errors.Add(GitMissing);
        }

        errors.AddRange(view.FailedRepos.Select(repo => $"Can't read commits in {OneLine(repo)}."));
        return Result(w => WriteItem(w, view, errors));
    }

    private void WriteItem(Utf8JsonWriter w, WorkItemView view, IReadOnlyList<string> errors)
    {
        w.WriteNumber("item", view.Item);
        if (view.IndexUnreadable)
        {
            w.WriteNull("notes");
        }
        else
        {
            CliJson.Strings(w, "notes", view.Notes.Select(OneLine));
        }

        if (view.TodosUnreadable)
        {
            w.WriteNull("todos");
        }
        else
        {
            w.WriteStartArray("todos");
            foreach (TodoItem todo in view.OpenTodos.Concat(view.DoneTodos))
            {
                w.WriteStartObject();
                w.WriteString("due", Date(todo.Due));
                CliJson.WriteTime(w, "time", todo.Time);
                w.WriteString("text", OneLine(todo.Text));
                WriteDate(w, "done", todo.Done is null ? null : view.DoneDate(todo));
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        if (view.IndexUnreadable)
        {
            w.WriteNull("people");
        }
        else
        {
            w.WriteStartArray("people");
            foreach (WorkItemPerson person in view.People)
            {
                w.WriteStartObject();
                w.WriteString("name", OneLine(person.Name));
                w.WriteNumber("count", person.Count);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteStartArray("meetings");
        foreach (Appointment meeting in view.Meetings.Where(IsPublic))
        {
            WriteAppointment(w, meeting);
        }

        w.WriteEndArray();
        if (view.CommitsKind != WorkItemCommitsKind.Read)
        {
            w.WriteNull("commits");
        }
        else
        {
            w.WriteStartArray("commits");
            foreach (WorkItemCommit commit in view.Commits)
            {
                w.WriteStartObject();
                w.WriteString("repo", OneLine(commit.Repo));
                w.WriteString("hash", OneLine(commit.Hash));
                w.WriteString("date", Date(commit.Date));
                w.WriteString("subject", OneLine(commit.Subject));
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        Errors(w, errors);
    }

    // An appointment whose title or location holds #private is left out, like a #private line.
    private static bool IsPublic(Appointment appointment) =>
        !PrivateText.IsPrivateLine(appointment.Title)
        && !(appointment.Location is { } location && PrivateText.IsPrivateLine(location));

    private void WriteAppointment(Utf8JsonWriter w, Appointment appointment)
    {
        w.WriteStartObject();
        w.WriteString("start", CliJson.Time(appointment.Start, zone));
        w.WriteString("end", CliJson.Time(appointment.End, zone));
        w.WriteBoolean("allDay", appointment.AllDay);
        w.WriteString("title", OneLine(appointment.Title));
        WriteText(w, "location", appointment.Location);
        w.WriteEndObject();
    }

    // Reads todos.json (and its archive) only: the clock is used by writes, which this server never makes.
    private TodoStore NewTodoStore() =>
        new TodoStore(root, () => today.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));

    private static void Errors(Utf8JsonWriter w, IEnumerable<string> errors) => CliJson.Strings(w, "errors", errors);

    private static void WriteText(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null)
        {
            w.WriteNull(name);
        }
        else
        {
            w.WriteString(name, OneLine(value));
        }
    }

    private static void WriteDate(Utf8JsonWriter w, string name, DateOnly? value)
    {
        if (value is { } day)
        {
            w.WriteString(name, Date(day));
        }
        else
        {
            w.WriteNull(name);
        }
    }

    // A string argument, or null when it is missing or no string.
    private static string? Text(IDictionary<string, JsonElement> arguments, string name) =>
        arguments.TryGetValue(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    // A missing or null date is no limit; anything but a yyyy-MM-dd string is false.
    private static bool TryDate(IDictionary<string, JsonElement> arguments, string name, out DateOnly? date)
    {
        date = null;
        if (!arguments.TryGetValue(name, out JsonElement value) || value.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (value.ValueKind != JsonValueKind.String || !DateOnly.TryParseExact(
            value.GetString(), DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day))
        {
            return false;
        }

        date = day;
        return true;
    }

    // The work item number: a JSON integer from 1 to MaxItem, or a string like "1234" or "#1234".
    private static bool TryItem(IDictionary<string, JsonElement> arguments, out int item)
    {
        item = 0;
        if (!arguments.TryGetValue("number", out JsonElement value))
        {
            return false;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            return value.TryGetInt32(out item) && item >= 1 && item <= MaxItem;
        }

        return value.ValueKind == JsonValueKind.String && WorkItemParser.TryParseNumber(value.GetString(), out item);
    }

    private static CallToolResult Result(Action<Utf8JsonWriter> body)
    {
        using MemoryStream stream = new MemoryStream();
        using (Utf8JsonWriter writer = new Utf8JsonWriter(stream, WriterOptions))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        return new CallToolResult { Content = [new TextContentBlock { Text = Encoding.UTF8.GetString(stream.ToArray()) }] };
    }

    private static CallToolResult Error(string text) =>
        new CallToolResult { Content = [new TextContentBlock { Text = text }], IsError = true };

    private static string OneLine(string text) => SafeText.Clean(text).Replace('\n', ' ');

    private static string Date(DateOnly date) => date.ToString(DateFormat, CultureInfo.InvariantCulture);
}
