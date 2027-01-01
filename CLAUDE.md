# Context — conventions

Every factory agent reads this file before working on Context. Keep it short and accurate.

- **What it is:** a personal app for keeping information in one place, with two front ends: a desktop app
  (`Context.Desktop`) and a scriptable command-line tool (`context`). The user stores notes as Markdown files in a
  `Context` folder inside their app data folder (`Environment.SpecialFolder.ApplicationData`). It shows the day's
  appointments from `.ics` files in `<root>/calendar/`; later it will pull in information from email and other
  sources.
- **How it runs:** two front ends over the same Core stores and the same data folder: the desktop app (a Photino
  window, see the desktop layout) and the command line (one command per process, see Command line). There is no
  terminal UI: `context` without arguments is a usage error.
- **Data is plain, except sensitive notes:** every file in the data folder is stored as plain bytes, except the notes
  the desktop user marked sensitive (`<Title>.ctxs`, see [Sensitive notes](docs/sensitive-notes.md) for keys, recovery
  and sealing). Todos, the inbox, calendar files and `context.db` are never sealed.
- **Owner-only files:** off Windows every data file Context writes is `0600` and every data folder it creates (missing
  parents too) `0700`, both through `PrivateFile` (`Create`/`Write` with `CreateNew`, `CreateFolder`; `Tighten` sets
  an existing `context.db` with group or other bits to `0600` before SQLite opens it; `OpenLock(path)` opens a lock
  file `OpenOrCreate` with `FileShare.None`, `0600` off Windows; `OpenAppend(path)` opens or creates a file at its end,
  for adding to it, `0600` off Windows). `PrivateFileSourceTests` fails on any other `Directory.CreateDirectory(`,
  `File.WriteAll` or writing `new FileStream(` in `src/`, apart from its allow-list (`NoteStore.WritePlainCopy` and
  `WritePlainCopyBytes`: a path the user picks). Existing files Context doesn't rewrite keep their mode. All of
  this is off for a command-line run under `CONTEXT_HOME` (docs/cli.md).
- **`SafeText.Clean`:** Text from disk or other outside sources (note text and names, OS exception messages, later
  email and calendar data) goes through `SafeText.Clean` before it is shown: it keeps `\n`, turns `\r\n` into `\n` and
  `\t` into 4 spaces, and replaces every other C0/DEL/C1 control with `�` (U+FFFD). Every invisible character
  (`SafeText.IsInvisible`: a Format character other than U+200D, U+2028/U+2029 or a lone surrogate) becomes `�` too
  (job 897). One-line fields also turn `\n` into a space (`Cli`'s `OneLine`, `DesktopText.OneLine`). Never write such
  text to the terminal or the page raw.
- **Parameterized SQL only:** `TagIndex` keeps the index in SQLite at `<root>/context.db` (`Microsoft.Data.Sqlite`,
  `Pooling=False`, parameterized SQL only); see [docs/tags.md](docs/tags.md).
- **Calendar link:** The link is a **bearer secret**: `CalendarLink(root)` keeps it in `<root>/calendar-link.txt` (one
  line, temp file + move, mode `0600` off Windows) and it is only ever shown as `CalendarLink.Mask`
  (`https://<host>/…`); never echo it, put it in another file or render an exception message that could hold it. The
  desktop's rule for it is under **Desktop rules** below; the feed is in [docs/views.md](docs/views.md).
- **New features are desktop-only.** Don't add a CLI command (or a new CLI option) for a new feature unless its story
  asks for one, for example because another app or a script needs it. The commands below stay and keep working; a feature
  that changes what one of them prints or does updates it and its tests.
- **Stack:** .NET 10 (`net10.0`), C# with nullable reference types and implicit usings on. `Microsoft.Data.Sqlite`
  10.0.14 for `context.db` (referenced by `Context.Core` only; it reaches the command-line tool and the desktop
  through the project reference); `Anthropic` 13.25.0 (Apache-2.0, Core, named only in `ClaudeClient.cs`; every AI
  request goes through `AiRequests`, see [docs/ai.md](docs/ai.md)). The command-line tool's only package is
  `ModelContextProtocol.Core` 2.4.1 (Apache-2.0, the official MCP SDK for `context mcp`, see
  [docs/mcp.md](docs/mcp.md)). Tests: xUnit.
  Desktop: `Photino.Blazor` 4.0.13 (Apache-2.0; Blazor in the OS web view: WebView2 / WKWebView), `Context.Desktop`
  only; its tests use `bunit` 2.13.3 and `Jint` 4.17.0 (BSD-2, test project only; runs the editor bundle).
  The desktop tests pin `Microsoft.Extensions.Validation` 10.0.16 directly (security fix GHSA-rqwp-67g9-2w53 of
  bunit's 10.0.13); drop the pin once bunit asks for 10.0.16 or later (see docs/release.md).
  `Velopack` 1.2.161 (MIT; the Windows installer and updater, the macOS updater), `Context.Desktop`
  only; its version must equal the `vpk` tool version of both desktop jobs in `release.yml` (`ReleaseWorkflowTests`
  compares them), so change both together. `Microsoft.WindowsAppSDK.InteractiveExperiences` 1.8.260708001 (Microsoft
  licence; the Windows title bar), `Context.Desktop`'s Windows target `net10.0-windows10.0.19041.0` only (the desktop
  builds `net10.0` too, for macOS and every test), self-contained and unpackaged (see
  [docs/release.md](docs/release.md)). `Verdict.DecisionUi` 0.2.0 (FSL-1.1-ALv2, from GitHub Packages; the screen of
  an open question, record 750), `Context.Desktop` only: restoring it needs a `read:packages` token in the environment
  ([README.md](README.md), Building Context); changes to that screen are made in Verdict.
  Editor bundle: `src/Context.Desktop/editor/` is an npm project (exact versions in `package.json`, `package-lock.json`;
  ProseMirror + prosemirror-markdown/markdown-it, esbuild; licenses in `THIRD-PARTY-LICENSES.txt`, update it when a
  package changes). After changing `editor/src/*`, run `cd src/Context.Desktop/editor && npm install && npm run build`
  (Node from `brew install node`) and commit the rebuilt `wwwroot/editor/editor.js` and `editor.css`, and
  `wwwroot/mermaid/mermaid-frame.js` (the build's second bundle, `mermaid` 12.3.0 MIT, from `src/mermaid-frame.js`;
  `THIRD-PARTY-LICENSES.txt` has a second part for it that lists every package with bytes in that bundle, nested copies
  included, so regenerate that part when `mermaid` changes); `dotnet build` and `dotnet test` never need Node.
  `node_modules` is ignored and `editor/**` is excluded from the C# project. What the editor bundle does is in
  [docs/desktop-editor.md](docs/desktop-editor.md).
- **Build:** `dotnet build` (must stay at 0 warnings)
- **Test command:** `dotnet test`
- **Run:** `dotnet run --project src/Context -- help` (command line; any `Cli` command after `--`),
  `dotnet run --project src/Context.Desktop -f net10.0` (desktop window; on Windows
  `-f net10.0-windows10.0.19041.0` for the Windows build with its own title bar).
  To check a change by eye, start the app only on a throwaway folder: set `CONTEXT_DESKTOP_HOME` to a new folder (see
  `docs/testing.md`).
- **Style:**
  - `Cli` writes plain text through injected `TextWriter`s (stdout, stderr) and mentions no `Console.` (checked by
    `CliTests`); only `Program.cs` names `Console`. The desktop shows text through Blazor components only.
  - Text from outside sources goes through `SafeText.Clean` before it is shown (see above).
  - File-scoped namespaces, `internal sealed` unless a type must be public.
  - No primary constructors anywhere (classes, structs or positional records). Write a conventional constructor that
    assigns to fields or properties.
  - Private fields are camelCase **without** a leading underscore (`stdout`, not `_stdout`). `this.` only where a
    field and a constructor parameter share a name.
  - No `var`: always write the explicit type. Braces on every `if`/`else`/`for`/`foreach`/`while` body, even single
    lines.
  - `.editorconfig` holds these rules. The build enforces it (`EnforceCodeStyleInBuild`), so a style break is a build
    warning, and builds must stay at 0 warnings.
  - `Run` returns a process exit code: 0 for success, non-zero for errors.
  - No new NuGet packages without a reason in the spec. The approver escalates any new dependency.
- **Git:** `develop` is the working branch: factory work branches off it as `factory/<job-id>` and is merged back with
  `--no-ff`. `main` holds releases only and is pushed to only for a new release.
  `.gitignore` is the standard `dotnet new gitignore`.
- **Changelog:** builders add one entry file per job, `changelog/<job number>-<slug>.md`: one or two plain sentences on
  what changed for the user (at most 300 characters, no heading or bullet, no private data). A job without a visible
  change writes `Small improvements behind the scenes.` Reviewers check that the entry is there and fits the change. No
  job edits `CHANGELOG.md`: a release collects the entries (see [docs/release.md](docs/release.md)).
- **Data step in Core, drawing in the front end:** a view's Core data step returns plain types (a kind plus raw text,
  never markup, never cleaned or escaped, no exception messages). The front ends (`Cli`, and the desktop components
  through `DesktopState`) only map that view to their output. Cleaning (`SafeText.Clean`, `DesktopText.OneLine`),
  fixed message texts and row caps live in the front end, so each one draws the same data its own way.
  View records (and `DueTodo`, `LinkedNote`, `RelatedNote`) override `ToString()` to return only their type name, so
  their raw text never leaks through formatting; nobody formats a view directly.
- **Desktop rules:** the Core writing calls (`Create`, `Save`, `SaveIfUnchanged`, `Add`, `Complete` (also
  `NoteTodos.Complete`), `Reopen` (both), `RemoveLastLine` (`DoneLog`), `Set`, `Clear`, `Delete`,
  `Rename`, `CreateChild`, `Move`, `MoveWithNote`, `RemoveUnlinked`,
  `DeleteUnused` (`NoteAttachments`), `ClearCache`, `Capture` (`Inbox.Capture`), `MarkNotified` (named only in `TodoStore.cs` and
  `DesktopActions.cs`), `SetActive`, `SetPriority`, `SetTextAndDue` (one todo), `Snooze` (`InboxTriage.Snooze`;
  `InboxTriage.Remove` is checked on its own, since components remove from their own lists), `Ensure`
  (`DailyNote.Ensure`, `MeetingNote.Ensure`, `Briefing.Ensure`, `ChangelogNotes.Ensure`), `MarkChangelogSeen`
  (`SettingsStore`), `SaveAiEnabled`, `SaveAiModel` and `AiRequests.SendAsync` (job 1087),
  `SaveAiBudget` and `SaveAiPrices` (job 1094),
  `ChangeHeadings` (`MeetingHeadings`), the note history (`Keep`, `RemoveHistory`, `RestoreVersion`,
  `ProtectVersion`, `UnprotectVersion`; of the last three only the calls on `Actions`, such as
  `Actions.RestoreVersion(`, are allowed in a `.razor` file), `ThinByAge` (`NoteHistory`) and `SaveThinByAge`
  (`SettingsStore`, job 1092), `CreateWithText`
  (`CreateNoteFromTemplate`), `ImportGraph`
  (`LogseqImport`), `WriteBackup` (`GraphBackup`), `SaveBackupFolder` and `SaveBackupTime` (`SettingsStore`,
  job 1079), `RestoreBackup` (`GraphRestore`), `RemoveFolderPaths` and `CloseFolder` (called by it, job 1088),
  `SaveFlaggedMail` and `FlaggedMailIds.Save` (job 1004), `Decide` and `AddOption` (`DecisionAnswer`, the note texts
  of an open question's page, job 1125), `SendToVerdict` (`VerdictIntake`, job 1136), `ReplaceDecision`
  and `AppendDecision` (`VerdictEdit`, job 1138), `HabitStore`'s `AddHabit`, `RenameHabit`, `RemoveHabit` and `SetTick`
  (job 1182; of these only the calls on `Actions`, `Actions.AddHabit(`, `Actions.RenameHabit(` and
  `Actions.RemoveHabit(`, are allowed in a `.razor` file), the day's end
  (`CloseDay`, `RefreshStandup`, `MoveTodos`, `MoveDue`), and for sensitive notes `Seal`, `AddRecipient`,
  `DeleteSensitive`, `CreateMachineKey`, `StoreRecoveryPublicKey`, and for graphs (job 666) `GraphRegistry`'s `Register`,
  `Unregister` and `SaveChoice`) appear only in `DesktopActions.cs` (exemptions: `GraphStart.cs`'s one
  `SaveChoice(GraphRegistry.DefaultName)` for `Open default`,
  `DotNetObjectReference.Create(` once in `EditorInterop.cs`, `ECDiffieHellman.Create(` in `SealedNote.cs`,
  `WindowsKeyStore.cs`, whose .NET calls change the certificate store and which names no Core store, `File.`,
  `Directory.` or `Path.`, the one `Directory.Delete(workFolder, recursive: true);` in each of `MacPdfRenderer.cs` and
  `WindowsPdfRenderer.cs` (its own new folder under the system temp folder), and (PR #7) the editor file layer,
  which writes only for `DesktopActions`:
  `JournalDirectory.Mutations.cs`, which on Windows renames only through the identity-checked handle
  (`NtSetInformationFile`, `FileRenameInformation`, no replace), and `JournalDirectory.Edit.cs` with its in-memory
  observation, undo and recovery records; the reads still write only through `TagIndex.Sync` and
  `CalendarFeed.Fetch`, as on the command line).
  `DesktopActions` is named only by `.razor` files, `Program.cs` and `StateComponent`, never by `DesktopState`,
  `DataWatcher` or `DesktopSnapshot`, so nothing writes on render, refresh, the watcher or the tick. The named
  exception: `Program.cs`'s `AutoWrites` (once at start and in the briefing timer) calls only
  `DesktopActions.AutoBriefing()` (nothing ends the day by itself), `DesktopActions.AutoReminders()` runs once at start before `AutoWrites`
  and on its own timer every `ReminderInterval` (30 s, first after half of it, so it doesn't collide with the briefing
  timer), `DesktopActions.AutoOpenToday()` runs once at start after the first `AutoReminders()` and before the
  first `AutoWrites` (it creates today's daily note when missing), `DesktopActions.AutoOnThisDay()` runs once
  right after it (it may write the On this day banner's `lastShown`), and `DesktopActions.AutoFlaggedMail()` (job 1004,
  flagged Outlook mail to the inbox) runs once at start after the first `AutoWrites` and on its own timer every
  `FlaggedMailInterval` (5 min); these are the only methods `Program.cs` calls on
  the actions and named by no other `.cs` or `.razor` file, so the automatic writes (the morning briefing,
  today's note and the banner's date at start) still write only through `DesktopActions.cs`; `Briefing.Ensure`,
  `DesktopState.OfferBriefing`, `DesktopState.OfferStartNote` and `DesktopState.OfferOnThisDay` are called only there.
  In `.razor` files every `@code` method that calls `Actions.` is bound by an event attribute in the same file
  (`@on<event>=` on an element or an `On<Event>=` callback parameter on a component), is no lifecycle method
  (`OnInitialized*`, `OnParametersSet*`, `OnAfterRender*`, `SetParametersAsync`, `BuildRenderTree`) and is called by
  no other method; no `.cs` file calls `Actions.`. Destructive actions take a `Confirmation`, and `new Confirmation(`
  appears only in `ConfirmDialog.razor`.
  `Velopack` is named only in `VelopackUpdateSource.cs` and `Program.cs`; the update classes (`IUpdateSource.cs`,
  `StartupUpdate.cs`, `VelopackUpdateSource.cs`, `MacAppBundle.cs`, `MacAppQuit.cs`, `RunningCopies.cs`) never mention
  `NoteStore`, `DefaultFolder`, `DesktopActions`, `Environment.GetEnvironmentVariable`, `args` or `Console.` (also
  `UpdateOutcome.cs` and `UpdateStatus.cs`); only `StartupUpdate.Closing` starts the updater; the one write of an update
  is `UpdateLog.cs`'s `.logs/update.log` (only through `PrivateFile`, no `Move`/`Delete`, names no store or actions),
  built in `Program.cs` on `NoteStore.DefaultFolder()`; no test references `VelopackUpdateSource` (tests use
  `FakeUpdateSource`, never the network).
  **Launcher rule:** `Process` / `System.Diagnostics` appear only in `ShellNoteLauncher.cs`, `ShellUrlLauncher.cs`,
  `SystemNotifier.cs` and `MacScreenCapture.cs`, each named only in itself and in `Program.cs`, and outside the
  desktop only in Core's `GitCommitLog.cs` and the command line's `ProcessDesktopLauncher.cs` (all `ArgumentList` only, never a shell; `WorkItemSourceTests`); no test names
  `ProcessDesktopLauncher`; no test names `MacScreenCapture` or `MacGlobalHotkey` (tests use `FakeScreenCapture` and
  `FakeGlobalHotkey`); only `SystemNotifierTests` names `SystemNotifier`, through its fake runner (`FakeHelperRunner`,
  never a real process; other tests use `FakeNotifier`, which records `(title, body)` and can throw), and the notifier
  passes the text only as arguments or environment values. The only path `ShellNoteLauncher`
  ever gets is a checked note or attachment path (a note from `List()`, or an attachment PDF
  `NoteAttachments.TryResolve` accepted), and the only folder it gets is the fixed crash folder `<root>/.logs`
  (`CrashHint.Folder`); no user text becomes a path or an argument; no test references `ShellNoteLauncher` (tests use
  `FakeNoteLauncher`, which records paths and can throw).
  **Web links:** `IUrlLauncher.Open(Uri)` is a launcher of its own, never `INoteLauncher`; `ShellUrlLauncher`
  (`Process.Start` with `UseShellExecute = true`, `FileName = uri.AbsoluteUri`, no arguments) is the last
  `DesktopActions` constructor argument but one from `Program.cs` (the `IPdfRenderer` is last), and only
  `DesktopActions.OpenWebLink(href)` calls it (never writes or refreshes): `WebLink.TryParse` (1 to 2048 chars, no
  whitespace, control or invisible char, scheme `http`, `https` or `mailto` (any case), http(s) with `//`, a host
  and no userinfo, `Uri.TryCreate` absolute) gives Done, else Refused `Can't open this link.` (Failed with the same
  text when the launcher throws); an `outlook:<EntryID>` href (`FlaggedMailLine.TryParseLink`, job 1004) goes to
  `DesktopState.OpenMailById`, never the launcher; `Main.OpenWebLink` shows it as a red status line. It is the one
  file exempt from the calendar-link-text rule (it reads only the checked web link's `AbsoluteUri`); no test
  references `ShellUrlLauncher` (tests use `FakeUrlLauncher`, which records `Uri`s and can throw).
  Outside text goes through `DesktopText.OneLine` and Blazor's default encoding: never `MarkupString`,
  `AddMarkupContent` or `@((` raw markup; no `style=`, `<a `, `<form` or `<script` in `.razor` files; every `<button`
  has `type="button"`; no plain HTML event attributes (`on<event>=` without `@`); only `EditorInterop.cs` mentions
  `IJSRuntime`/`JSRuntime`/`JSInvokable`, and its `[JSInvokable]` methods only raise events (never `Actions.`). The
  editor sources (`editor/src/*.js`) use no `innerHTML`, `outerHTML`, `insertAdjacentHTML`, `document.write`, `eval`
  or `new Function`. Every `<input>` is `type="checkbox"`, `"text"`, `"date"`, `"time"`, `"search"`, `"password"` or
  `"color"`, without `@bind`, and there is no `<textarea>`. No CDN or external fonts; error lines are fixed texts, never
  exception messages.
  The calendar link is a bearer secret: in `Context.Desktop` the type `CalendarLink` is named only in `Program.cs`,
  `DesktopState.cs` and `DesktopActions.cs`; no file calls `.Get()` on it or reads `.AbsoluteUri`, `.OriginalString`,
  `.PathAndQuery` or `.Query`; `CalendarLinkView.Run` is named only in `DesktopActions.cs`, and components name only
  `CalendarLinkView`/`CalendarLinkViewKind`, so the page sees the mask alone. No `.razor`, `.cs`, `index.html` or
  editor source names `localStorage`, `sessionStorage`, `indexedDB`, `document.cookie`, `NavigationManager` or
  `NavigateTo`, and `SettingsPanel.razor`, `DesktopActions.cs` and `DesktopState.cs` name no `ILogger`, `Console.`,
  `Debug.` or `Trace.`. Colours by CSS class (`accent`, `grey`, `red`, dates `overdue`/`today`/`later`); long lines
  cut by CSS with the full text in `title`.
  The Windows App SDK (`Microsoft.UI`, `WindowsAppSDK`) is named only in `WindowsTitleBar.cs` (compiled for the
  Windows target only) and the project file; everything else talks to the title bar through `ITitleBar`
  (`DesktopSourceTests`; see [docs/desktop.md](docs/desktop.md)).
- **bUnit wait rule:** A `WaitForAssertion` that waits for work behind `Task.Run` (such as every wait in
  `SensitiveFlowTests`, which runs real ECDH and AES-GCM) passes an explicit, bounded timeout from a named constant in
  its class, and no test ever changes `BunitContext.DefaultWaitTimeout`. The guard finds every `.cs` file under
  `tests/Context.Desktop.Tests/` that calls `WaitForAssertion`, `WaitForState` or `WaitForElement`; each has exactly
  one `Wait` constant (10-30 s) passed as the last argument of every wait; a new test file needs no registration.
  Any component's render re-parses the whole rendered markup, so a test that compares elements or clicks right after
  opening a note first waits until the page's own `Task.Run` loads have rendered (`MainTests.OpenFull` waits until
  `.links-panel` shows no `Loading…`). A `WaitForAssertion`/`WaitForState` re-checks only after a render, so a wait on
  state that is not rendered (set off the renderer with no render after it) awaits a task with the class's `Wait`
  instead (the window close completes `DesktopFixture.Closed`, and no wait lambda reads `CloseCalls`, checked by
  `WaitTimeoutSourceTests`; `DesktopFixture.CloseAfter` holds a close until a test lets it go).
  A test that compares `RenderCount` after an action that refreshes the state first awaits
  `DesktopState.ReloadsSettled()` with its `Wait` (`StateComponent` counts every `Changed` reload through
  `BeginReload`/`EndReload`), then an empty `cut.InvokeAsync`. A test that clicks and then asserts the click's effect
  uses `await ClickAsync` on an element found right before the click, never the fire-and-forget `Click()`
  (`ReviewPanelTests`). On a page that renders again by itself (a save followed by `OnThemeChanged`, `Load()` or a
  `DesktopState` reload), the click goes through `StaleClick.ClickAsync(cut, selector)`, which finds the element again
  only on `UnknownEventHandlerIdException` (at most 5 attempts, no sleep), after the test waits for the settled page
  (`SettingsPanelTests.Appearance_Click_SavesMovesPressedAndAppliesTheme`).
  The test project layouts, the hang timeout and the unbounded-wait rules are in [docs/testing.md](docs/testing.md)
  and [docs/release.md](docs/release.md).
- **Packages:** A package change (a `.csproj`, a lock file, `editor/package.json` or `THIRD-PARTY-LICENSES.txt`) also
  updates the root `DEPENDENCIES.md` (one row per name + version with licence, `Use` and licence link);
  `DependencyListTests` checks it. Every project commits its `packages.lock.json`; a package change has to commit the
  updated lock files (run `dotnet restore`). `PackageLockTests.cs` checks them. The full lock-file rule is in
  [docs/release.md](docs/release.md).

## Docs
- Read the topic file before you change its area.
  - [docs/tags.md](docs/tags.md): tag, link, mention and attribute parsers, `TagIndex`, search, decisions, glossary,
    boards.
  - [docs/views.md](docs/views.md): review view, done log, current view, calendar folder, Exchange link and feed.
  - [docs/storage.md](docs/storage.md): notes, subpages, templates, attachments and todos on disk.
  - [docs/sensitive-notes.md](docs/sensitive-notes.md): sealed notes: format, keys, recovery, actions, UI, rules.
  - [docs/note-history.md](docs/note-history.md): note versions and the history panel.
  - [docs/context-pro.md](docs/context-pro.md): the Context Pro licence.
  - [docs/cli.md](docs/cli.md): any `context` command, its output, options and exit codes.
  - [docs/mcp.md](docs/mcp.md): `context mcp`, the read-only MCP server: tools, `#private` filter, client setup.
  - [docs/graphs.md](docs/graphs.md): graphs (several data folders): `graphs.json`, precedence, checks, desktop start.
  - [docs/backup.md](docs/backup.md): the backup ZIP of a graph: what goes in, what stays out (a new secret file must be
    added), naming, the setting, the restore into a new graph.
  - [docs/verdict.md](docs/verdict.md): sending an open question to the app Verdict, its limits, the status shown, and bringing
    a decision back into a note.
  - [docs/release.md](docs/release.md): strong name, lock files, hang timeout, timing tests, CI, the changelog and the
    release workflow.
  - [docs/layout.md](docs/layout.md): files in the solution, `src/Context.Core/` and `src/Context/`,
    `InternalsVisibleTo`.
  - [docs/desktop.md](docs/desktop.md): desktop wiring: `Program.cs`, `DesktopState`, the watcher, the status bar,
    components.
  - [docs/desktop-editor.md](docs/desktop-editor.md): the editor bundle: code in notes, code blocks, theme, Jint test
    hooks.
  - [docs/desktop-editing.md](docs/desktop-editing.md): editor, auto save, meeting and daily notes, day end, briefing.
  - [docs/desktop-pages.md](docs/desktop-pages.md): desktop pages, import/export/share, LogSeq import, sidebar, top
    bar, capture, triage.
  - [docs/desktop-features.md](docs/desktop-features.md): editor extras, sidebar panels, Outlook, Teams calls, Mail digest,
    mail files, paste, screenshots, crash log, update.
  - [docs/split-view.md](docs/split-view.md): the desktop split view: two note panes, the active pane, the divider
    and the saved `split` setting.
  - [docs/key-bindings.md](docs/key-bindings.md): the changeable app shortcuts: registry, `settings.json`, matching,
    reserved keys, the Settings section.
  - [docs/ai.md](docs/ai.md): AI requests to Claude: the one layer, the dialog that asks, Settings, the log.
  - [docs/journal.md](docs/journal.md): the journal page (`/journal`), Core's `Journal`, its bound files and
    Outlook reads.
  - [docs/habits.md](docs/habits.md): habits and their daily ticks: `habits.json`, limits, the `{{habits}}` widget
    in a daily note, the Settings section.
  - [docs/on-this-day.md](docs/on-this-day.md): the On this day banner, its matching rule, setting, top-bar button
    and page.
  - [docs/changelog-notes.md](docs/changelog-notes.md): the changelog notes at a new release's first start.
  - [docs/testing.md](docs/testing.md): the test projects, their helpers and the full wait rules.
  - [docs/decisions/README.md](docs/decisions/README.md): index of the records with the lasting decisions from grills
    (`NNN-slug.md`); a spec builds on them, and the job that ships the item marks its record done.
  - [docs/glossary.md](docs/glossary.md): terms the code, docs and backlog use with one meaning (not the app's
    Glossary page, which is in docs/tags.md).

## Lessons
- Guard async UI work: check a disposed flag set in Dispose before InvokeAsync or StateHasChanged, catch errors in fire-and-forget tasks, and let only the newest of overlapping loads apply.
- Wrap new comment and doc lines to the width of the lines around them; never leave one very long line.
- Before you call the build clean, run dotnet build --no-incremental -warnaserror; an incremental build skips the analyzers.
- In tests, wait for an event or state the code reports, never a fixed time (a limit only bounds it); in bUnit, let the page's loads finish before the next click or check.
- For a change to how the window looks, run the app and check it in every theme it touches; if you cannot, say so in build.md.
- When you add or change a file the spec's Scope doesn't name, list it in build.md with one line on why.
- When a change alters what code does or how it looks, search for comments and doc comments that describe the old behaviour and update them.
- In a spec, search the tests for every key, selector or rule you change, and list each existing test the change flips in Scope with its new expectation.
- Insert new doc text only at a sentence or paragraph boundary, never inside a code span; reread the whole paragraph after the edit.
- For each new guard or branch, add a test that fails if the guard is removed.
