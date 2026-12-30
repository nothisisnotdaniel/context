# MCP server

Read this before you change `context mcp`, `ContextMcpServer`, `StdioMcpHost` or the `#private` filter
(`PrivateText`).

## What it is

`context [--graph <name>] mcp` (job 668) serves one graph's notes, todos and today's calendar to an MCP client such
as Claude Code over the standard input and output, with the official C# SDK `ModelContextProtocol.Core` (low-level
handlers, no hosting package). It is read only: no tool writes a file. The graph is resolved once at start like every
other command (`--graph`, then `CONTEXT_GRAPH`, then the saved choice, then `default`, see [graphs.md](graphs.md));
an unknown graph is the usual one stderr line, exit 1, and the server does not start. `mcp` with anything else
(another argument, `--json`) is the usage error `Type: context [--graph <name>] mcp with nothing else.` (exit 2).

## Wiring

- `Cli` never reads the standard input: `mcp` calls the init property `Mcp` (`IMcpHost`, `int Serve(string root)`)
  with the resolved root and returns its result. Only `Program.cs` builds `StdioMcpHost` over
  `Console.OpenStandardInput()`/`OpenStandardOutput()`, the local day, `TimeZoneInfo.Local` and `GitCommitLog`.
- `StdioMcpHost.Serve` runs `ContextMcpServer(input, output, root, today, zone, commitLog).RunAsync` to its end.
  `RunAsync` serves until the input stream ends (the client closes it) and then returns 0.
- Only protocol messages go to the output stream; the server writes nothing else there (a stray write breaks the
  client). It names no `Console`, `HttpClient`, `HttpMessageHandler` or socket type (`McpServerTests` scans for them).
- Tests: `McpServerTests` connects the SDK's `McpClient` to `ContextMcpServer` over two in-memory
  `System.IO.Pipelines` pipes; `CliTests` use `FakeMcpHost`.

## Tools

Every tool has `readOnlyHint: true`, `destructiveHint: false`, `idempotentHint: true`, `openWorldHint: false`. The
server offers no prompts and no resources. A result is one text block holding a JSON object (letters of every script
unescaped); dates are `yyyy-MM-dd`, times ISO 8601 with offset, missing values `null`. A tool error has
`isError: true` and one fixed text, never an exception message or a path; anything unexpected is
`Something went wrong. Nothing was read.`, an unknown tool `No such tool.`. Extra arguments (a `graph`, say) are
ignored.

| Tool | Arguments | Result |
|------|-----------|--------|
| `search_notes` | `query` (3 to 200 characters, or `#<n>` or `AB#<n>`), `from`, `to` (`yyyy-MM-dd`, optional) | `{"query":"budget","results":[{"note":"A","line":3,"text":"Budget 2027"}]}`, at most 50 hits, `SearchView` rules |
| `read_note` | `name` (matched like `note show`) | `{"name":"A","text":"..."}` |
| `list_todos` | none | `{"todos":[{"due":"2026-11-14","time":null,"text":"...","note":null,"status":"open","priority":"normal"}],"errors":[]}` like `todos --json` |
| `today_calendar` | none | `{"today":"2026-11-10","appointments":[{"start":"...","end":"...","allDay":false,"title":"...","location":null}],"errors":[]}` |
| `work_item` | `number` (1 to 999999999; a string like `"#1234"` works too) | `{"item":1234,"notes":[...],"todos":[{"due","time","text","done"}],"people":[{"name","count"}],"meetings":[...],"commits":[{"repo","hash","date","subject"}],"errors":[]}` like `item --json` |

Errors: a bad query is the CLI's text (`Type at least 3 characters to search.`, `Search text can be at most 200
characters.`); a malformed `from` or `to`, or `from` after `to`, is `Type from and to as yyyy-MM-dd.`; an unknown
note is `No such note.`; a bad number is `Type number as a work item number from 1 to 999999999.`.

A part that can't be read doesn't fail the tool: it is `null` (as in `item --json`: `notes` and `people` for
`context.db`, `todos` for `todos.json`, `commits` when git is missing or no repository is set up) and one fixed text
goes into `errors` (`Can't read context.db.`, `Can't read todos.json.`, `Can't read todos-archive.json.`,
`Can't read settings.json.`, `Can't read a calendar file.`, `Can't run git.`, `Can't read commits in <repo>.`).
`list_todos` and `today_calendar` have the same `errors` array: there a part that can't be read is left out of the
list instead of being `null`.

Calendar: `calendar/*.ics` plus the feed's cache file (`calendar-link.ics`) as it is on disk; the server never
downloads the feed. `today_calendar` uses the day the server started on. A feed cache without `BEGIN:VCALENDAR`
(changed by hand) adds nothing and no error; a cache the parser fails on for any other reason (job 942: any
exception except a fatal one, `ParserFailure.IsRecoverable`) adds nothing either, keeps the `calendar/*.ics`
appointments and puts `Can't read a calendar file.` into `errors` once. `ContextMcpServer`'s optional last
constructor parameter is the parser's zone-lookup seam for that parse (tests only).

## Privacy

- A note is private when `TagParser.Parse` of its text holds `private` (so one `#private` outside a code block
  (```` ``` ```` or `~~~`) makes the whole note private). Nothing of a private note leaves: no search hit, no `read_note` (it answers
  `No such note.`, the same as an unknown name), no note todo, no `work_item` note or person.
- A line is private when `TagParser.LineHasTag(line, "private")` holds, inside a fenced code block too (which
  `TagParser.Parse` skips). Such a line is left out of `read_note`, never a search hit (a note whose only hits are
  on such lines is dropped), never a todo (stored todos and note todos whose text holds it), and its `#<n>` and
  mentions don't count for `work_item`. A private fence line becomes a bare fence, so the other fences stay paired.
- The line rule hides only the tagged line itself: in an outline, the indented bullets under a `- ... #private`
  bullet still go to the client. Tag each line, or the note, to hide a whole block.
- A subpage of a private note is private too, at any depth (job 933): `Hidden/Child` and `Hidden/Child/Grand` are
  private when `Hidden` is, untagged, because the note or one of the notes above it (each part of the name before a
  `/`) is private. A note whose name only starts the same (`Hiddenness`) and a subpage of a public note stay public.
  A person page under a private note (`people/Anna Schmidt` under a `#private` `people`) gives no name either.
- A `[[link]]` to a private note in returned note text (`read_note`, search lines, todo texts of `list_todos` and
  `work_item`) becomes `[[private note]]`, heading and label parts included; every other character and every line
  stays, so line numbers don't change. A link's note is found like `/open` (`NameLookup.ResolveLink`: as written,
  ignoring case, with a trailing `.md`, with a `#heading`), then by the text before its first `|`. A link to no note
  is replaced too when a part of it before a `/` names a private note (job 1115: `[[Hidden/Missing]]`), so a missing
  subpage doesn't give its private parent's name. Fenced lines are replaced too; any other link to no note, a link to
  a public note, a plain mention of the name, a tag and a link inside an inline code span stay as written.
  Appointment titles in `today_calendar` and `work_item` meetings stay as written.
- `read_note` checks the notes above it and the notes its links name from their own text, so it needs no
  `context.db`; a note that can't be read counts as private. The other tools take the private notes from the index
  (`NotesWithTag("private")`); when `context.db` can't be read, `work_item` replaces every link in its todo texts and
  `list_todos` reads the notes' text instead.
- An appointment whose title or location holds `#private` is left out of `today_calendar` and `work_item` meetings.
- A private person page (`people/<Name>` with `#private`) gives no name: a mention or alias of it is shown as written,
  never as the page's title. When `context.db` can't be read, no mention resolves to a person page.
- A note that can't be read is `No such note.` too, so a read failure doesn't tell that a private note exists.
- Sensitive notes are never read: they are not listed, so no tool finds them.
- Core's `PrivateText` holds these rules; `SearchView.Build(..., leaveOutPrivate)` and
  `WorkItemView.Build(..., leaveOutPrivate)` apply them. The CLI and the desktop call them with `false`.

## Safety

- Every text goes through `SafeText.Clean`; note names, titles, locations and search lines are also one line.
- No tool writes a data file: the index sync writes only `context.db`; no daily note or page is created, no
  `todos.json` migration and no feed download happens (`McpServerTests` hashes every other file before and after).
- Note text reaches the AI client as data it may still act on (prompt injection): connect the server only to
  clients you trust, and keep what the client must not see `#private`.

## Client setup

Claude Code: `claude mcp add context -- context mcp` (or `-- context --graph work mcp` for another graph). Any
client that starts a local command over stdio works the same way.
