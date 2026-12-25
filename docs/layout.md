# Core and command-line layout

Read this before you add or move a file in `Context.slnx`, `src/Context.Core/` or `src/Context/`, or change who may see internals.

## Layout

- **Layout:**
  - `Context.slnx`: the solution. `Directory.Build.props` turns on `EnforceCodeStyleInBuild`, lock files and locked restore on CI,
    and public signing for all five projects (`SignAssembly`, `PublicSign`, `AssemblyOriginatorKeyFile` = `Context.snk`, `ContextPublicKey` = its hex).
  - `src/Context.Core/`: class library with the data and storage code, no UI. Its only package is
    `Microsoft.Data.Sqlite`. **No project references a terminal UI library** (`CoreDependencyTests` and
    `DesktopDependencyTests` fail on the removed console's library: assembly, package, restored graph or a mention in `src/`).
    Types stay `internal` in `namespace Context;`; `InternalsVisibleTo` grants `Context`, `Context.Tests`,
    `Context.Desktop` and `Context.Desktop.Tests`, each by name and `PublicKey` (`Key="$(ContextPublicKey)"`; every
    assembly is public-signed with the committed `Context.snk`, see **Strong name**). `Context` grants only
    `Context.Tests` and `Context.Desktop` only `Context.Desktop.Tests`, the same way; no `InternalsVisibleTo` is name-only.
    It holds the note files in `NoteStore.cs`, the todo list in `TodoStore.cs`, picking a todo by its text in `TodoPicker.cs`, todos inside notes in `NoteTodoParser.cs` and `NoteTodo.cs`, topics for the next 1:1 in `TopicParser.cs` and `MeetingTopics.cs`, review dates in `ReviewDateParser.cs` and `NoteReviews.cs`, work items in `WorkItemParser.cs`, `WorkItemView.cs` and `GitCommitLog.cs`, the desktop open request in `DesktopRequest.cs`, the graph registry (`graphs.json`, job 666, see [graphs.md](graphs.md)) in `GraphRegistry.cs`, tag parsing in `TagParser.cs`, the shared HTML page of a note in `NoteHtml.cs`, the mailto field filter of web links and shared pages in `MailtoLink.cs` (job 918),
    `[[note link]]` parsing in `NoteLinkParser.cs`, link rewriting on rename in `NoteLinkRewriter.cs`, the title line rewrite on rename in `NoteTitleLine.cs` (job 353), the image references of an imported file in `ImportImages.cs` (job 597), the total an import may read of its images and assets in `ImportBudget.cs` (job 927, with `ImportOverTotalException`), `@[person]` parsing and the `people` page names in `PersonParser.cs`, person aliases in `PersonAliases.cs`, `key:: value` parsing in `AttributeParser.cs`, the page types in `PageTypes.cs`, the SQLite tag and link index (with `NoteLink`, `NameLookup`) in `TagIndex.cs`, the desktop's recently opened notes (`recent.json`) in `RecentNotes.cs`, its pinned notes (`pinned.json`) in `PinnedNotes.cs`, the collapsed bullets (`collapsed-bullets.json`, job 587) in `CollapsedBullets.cs`, the `.ics` parser and `Appointment` in `IcsParser.cs`, recurrence rules in `Recurrence.cs`, the calendar
    folder reader and `CalendarDay` in `CalendarStore.cs`, the secret link file in `CalendarLink.cs`, the
    download and cache in `CalendarFeed.cs`, which parser exceptions a caller may catch in `ParserFailure.cs` (job
    942), the display sanitizer in `SafeText.cs`, bounded file reads (`BoundedFile.cs`, managed code only: a path `DeviceNames.IsDevicePath` matches (`DeviceNames.cs`, job 895: a `\\.\`, `\\?\` or `\??\` prefix or a Windows device file name such as `con.md`, on every OS) is refused first with `Not a regular file.`; a file that reports length 0 is returned empty without being opened, so a FIFO named `x.md` never blocks; an opened stream that can't seek is refused; over the cap it throws `FileTooLargeException : IOException` (`Too large.`); job 275: every full read of `.ics` files and the feed cache (`CalendarStore.ReadText`, `MaxFileBytes`), `todos.json` (`TodoStore.MaxFileBytes`, 5 MB; a directory named `todos.json` can't be read), `calendar-link.txt` (`CalendarLink.MaxFileBytes`, 4096) and notes (`NoteStore.Read`) goes through it; Core has no P/Invoke apart from `RegularFile.cs` (job 920: libc `open`, `fstat`/`statx` and `flock`, the
    regular-file open behind `PrivateFile.OpenLock`/`Rewrite`, `UpdateLog`, the crash `session` read and, job 927, the import reads `NoteStore.ReadImport`/`ReadImportImage`), checked by `CoreDependencyTests`) and the view data steps
    `CurrentView.cs` (the current view; meeting prep in `MeetingPrep.cs`), the daily note in `DailyNote.cs`, meeting notes in `MeetingNote.cs` (the agenda carry-over in `MeetingCarryOver.cs`, a series' earlier notes in `MeetingSeries.cs`), the Mail digest's rules in `MailDigest.cs`, note templates in `NoteTemplates.cs`, the done log in `DoneLog.cs` (job 293; the Last closed tasks list in `LastClosed.cs`, job 683), the inbox capture in `Inbox.cs` (its triage queue, remove and snooze in `InboxTriage.cs`), the day's end in `DayEnd.cs` (`settings.json` in `SettingsStore.cs`, custom themes in `ThemeStore.cs` and `ThemeColours.cs`, the preset themes in `ThemePresets.cs` from `Themes/*.json`), the morning briefing in `Briefing.cs`, the todo input rules (`TryParseDate`,
    `MaxTextLength`, `TryParseRepeat`, `NextDue`) in `TodoInput.cs`, the todo repeat in `TodoRepeat.cs`, waiting-for todos in `WaitingFor.cs`, `TagsView.cs` (tags), `LinksView.cs` (links), `PersonView.cs` (a person page), `FindView.cs` (`find`), `SearchView.cs` (`search`), `TagFilter.cs` (tag filters), `DecisionsView.cs` (`decisions`, with `DecisionParser.cs`), `GlossaryView.cs` (the glossary, with `GlossaryParser.cs`), `SimilarNotes.cs` (similar notes), `BoardView.cs` (tag boards), `ReviewView.cs` (the weekly review) and `CalendarLinkView.cs`
    (the calendar link), and the command ranking for the desktop palette in `CommandMatcher.cs`; the notes list is `NoteStore.List()` itself.
  - `src/Context/`: the command-line tool (references `Context.Core` by `ProjectReference`; its only package is
    `ModelContextProtocol.Core`; packed as the
    .NET tool `context`). `Program.cs` only wires things up: whatever the arguments, it sets UTF-8 output and returns
    `new Cli(...).Run(args)` over `Console.Out`/`Error`, `NoteStore.DefaultFolder()`, the local clock and a
    `SocketsHttpHandler` with `MaxAutomaticRedirections = 5`. The commands are in `Cli.cs` and the version text in
    `AppVersion.cs`. Data and storage go to Core. Job 668: the MCP server is `ContextMcpServer.cs`, served by
    `StdioMcpHost.cs` behind `IMcpHost.cs` (`Cli.Mcp`); its `#private` rules are Core's `PrivateText.cs` (see
    [mcp.md](mcp.md)).
