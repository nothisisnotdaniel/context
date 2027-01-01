# Test projects

Read this before you add a test class or a test helper, or a test that waits on rendered state.

## Test projects

  - `tests/Context.Tests/`: references both projects; test files use the file-scoped `namespace Context.Tests;`;
    one test class per production class (Core and `Cli` alike), `CiWorkflowTests.cs`, `CiChangesScriptTests.cs`,
    `ChangelogScriptTests.cs` (job 1060: `changelog.py` run with `python3` in a temp folder per test, the repo's waiting
    entries and the Changelog rule in `CLAUDE.md`), `ReleaseWorkflowTests.cs` and
    `CoreDependencyTests.cs` and `StrongNameTests.cs` (the workflows and their four jobs, the release scripts and the tool packaging, with
    `WorkflowYaml.cs` and its `WorkflowYamlTests.cs`; the architecture test: no P/Invoke (job 920: apart from `RegularFile.cs`) and no sealing code in Core,
    and no terminal UI assembly, package or source mention in any project; the strong-name test: the `Context.snk` key on
    Core, `Context` and the tests, keyed `InternalsVisibleTo`, a name-only `Context.Desktop` dynamic assembly refused, no
    tracked private key), plus shared helpers such as
    `RemovedFeature.cs` and `RemovedConsole.cs` (the names of the removed whole-folder protection and of the removed
    terminal console, spelled in pieces; `RemovedFeatureSourceTests.cs` fails when `src/`, `tests/` or this file
    names either again) and `FakeHttpHandler.cs` (canned HTTP responses). `NoteAndCalendarFiles.cs` snapshots the `.md`
    and `.ics` files under a folder with their bytes (job 1115). The view tests (`CurrentViewTests`, `ReviewViewTests`,
    `DoneLogTests` (the done log), `DoneLogViewTests` (its weeks), `LastClosedTests` (`LastClosed.Build`, job 683),
    `TagsViewTests`, `LinksViewTests`, `FindViewTests`, `SearchViewTests`, `DecisionsViewTests`,
    `CalendarLinkViewTests`) check the view data field by field. Note, todo, tag and calendar tests use their own temp
    folder (deleted in `Dispose`), never the real app data folder.
  - `tests/Context.Desktop.Tests/`: xUnit + bunit, references `Context.Desktop` and `Context.Core`; one test class per
    component or class, plus `EditorBundleTests` (Jint on the committed `editor.js` against `RoundTrip/lossless` and
    `RoundTrip/lossy` fixtures, compared with the C# parsers; `.gitattributes` keeps their bytes), `EditorJs` (bunit
    JSInterop setups for the page editor), `SummaryBundleTests` and `NoteSummaryTests` (the AI note summary in the bundle and through `Main`, job 1096), `TodoSuggestionsTests` (the AI todo suggestions through `Main`, jobs 1101 and 1102) and `TodoLineBundleTests` (a suggested todo below its line, in the bundle, job 1102), `EnterBulletBundleTests` (Enter in bullets with sub-bullets or a heading, in the bundle, job 1106), `EditingFlowTests` and `TodoEntryTests`, `StartupUpdateTests` (with `FakeUpdateSource`), `UpdateLogTests` (job 396, temp root, fixed clock), `MacAppBundleTests` (job 1066, temp bundles), `MacBundleLayoutTests` (job 1133: `macos-app.sh` on stand-in files with the app's real published names, from MSBuild and the static web assets manifest; on macOS also the real ad-hoc `codesign`; skipped on Windows), `RunningCopiesTests` (job 1066, made-up paths), `MacAppQuitTests` (job 1066, posts the quit notification itself, macOS only), `NoteActionsTests` (note actions, with `FakeNoteLauncher`), `WebLinkActionsTests` (`OpenWebLink`, with `FakeUrlLauncher`), `LinkCreateActionsTests` (`CreateLinkedNote`), `AppointmentNoteActionsTests` (`CreateAppointmentNote`, job 397), `CaptureActionsTests` (`CaptureText`), `TriageActionsTests` (the triage actions) and `TriagePanelTests` (the panel, `/triage` and the `Triage` button through `Main`), `MailDigestPanelTests` (the Mail digest page and `/digest` through `Main`, with `FakeOutlookSource`) and `MailDigestActionsTests` (`AcceptSuggestion`, `SetMailDigestEnabled`), `OutlookFilterDateTests` (job 950: the `Restrict` dates of `OutlookComSource` under fixed cultures, plain xUnit, no COM), `NoteTransferActionsTests` (`ImportNote`, `ExportNote`; sources and targets in `DesktopFixture.Outside`, with `FakeFileDialog` for the panels), `ShareActionsTests` (`ShareNote`), `PdfActionsTests` (`SharePdf`, with `FakePdfRenderer`: records the pages, can hold a render or throw) and `ShareDialogTests` (Share through `Main`), `SettingsPanelTests` (with the link-secrecy marker test through `Main`), `ThemeActionsTests` (job 341), `SidebarActionsTests` and `SidebarLayoutUiTests` (job 490), `PeoplePanelTests`, `ReviewPanelTests`, `DoneLogActionsTests` (the done-log append on completion) and `DonePanelTests` (the Done log page and `/donelog` through `Main`), `LastClosedActionsTests` (`DesktopState.LastClosed` and the note sources, job 683) and `LastClosedPanelTests` (the Last closed tasks panel and its jump to a line through `Main`; `EditorJs.LineJumps()` lists the `scrollToLine` calls), `CalendarLinkActionsTests`, `DayEndActionsTests` (`EndDay`), `StandupActionsTests` (`WriteStandup`), `StartNoteActionsTests` (`AutoOpenToday`), `BriefingActionsTests` (`AutoBriefing`, `OpenBriefing`), `ReminderActionsTests` (`AutoReminders`, with `FakeNotifier`), `SystemNotifierTests` (job 945: the real notifier over `FakeHelperRunner`/`FakeHelperProcess`, whose waits the test completes, never a real process; `DesktopFixture.ActionsNotifier` hands it to the actions), `NotifyLogTests` (job 945, temp root, fixed clock) and `TimedTodoTests` (the palette's timed `/todo`), `KeyDetailsTests`, `DesktopStrongNameTests` (the `Context.snk` key on `Context.Desktop` and its tests, keyed `InternalsVisibleTo`), `DesktopDependencyTests` (no terminal UI library, no Jint
    outside tests, exact npm versions, Velopack only in `Context.Desktop`), `DesktopSourceTests` (raw markup, risky elements,
    CSP, write sites, event-handler-only actions, button types, checkbox-only inputs, JS interop, the launcher rule, the calendar-link, browser-storage and logging rules, the transfer calls and no file system class in `.razor`), `DesktopFixture` (temp folder, deleted under the state's `indexGate` so a panel's index read never races it; injected
    day/clocks, `FakeHttpHandler` linked from `Context.Tests`, a `BunitContext` serving the state and the actions),
    `FileSnapshot` (bytes and last-write times of a folder, to prove nothing changed), `RepoFiles` and `WaitTimeoutSourceTests` (the wait rule). A `WaitForAssertion` that waits for work behind `Task.Run` (such as
    every wait in `SensitiveFlowTests`, which runs real ECDH and AES-GCM) passes an explicit, bounded timeout from a named
    constant in its class, and no test ever changes `BunitContext.DefaultWaitTimeout`. The guard finds every `.cs` file under `tests/Context.Desktop.Tests/` that calls `WaitForAssertion`, `WaitForState` or `WaitForElement`; each has exactly one `Wait` constant (10-30 s) passed as the last argument of every wait; a new test file needs no registration. Any component's render re-parses the whole rendered markup, so a test
    that compares elements or clicks right after opening a note first waits until the page's own `Task.Run` loads
    have rendered (job 175: `MainTests.OpenFull` waits until `.links-panel` shows no `Loading…`). A `WaitForAssertion`/`WaitForState` re-checks only after a render, so a wait on state that is not rendered (set off the renderer with no render after it) awaits a task with the class's `Wait` instead (job 204: the window close completes `DesktopFixture.Closed`, and no wait lambda reads `CloseCalls`, checked by `WaitTimeoutSourceTests`; `DesktopFixture.CloseAfter` holds a close until a test lets it go). A test that compares `RenderCount` after an action that refreshes the state first awaits `DesktopState.ReloadsSettled()` with its `Wait` (job 221: `StateComponent` counts every `Changed` reload through `BeginReload`/`EndReload`), then an empty `cut.InvokeAsync`. `DesktopState.TagsCalls` / `LinksCalls` (job 936, internal, read with `Volatile.Read`) count every `Tags()` / `Links()` call before its `Task.Run`, so a test checks directly that a sensitive note asks nothing and that a stale result was asked for and dropped. A test that clicks and then asserts the click's effect uses `await ClickAsync` on an element found right before the click, never the fire-and-forget `Click()` (job 222: `ReviewPanelTests`). On a page that renders again by itself (a save followed by `OnThemeChanged`, `Load()` or a `DesktopState` reload), the click goes through `StaleClick.ClickAsync(cut, selector)`, which finds the element again only on `UnknownEventHandlerIdException` (at most 5 attempts, no sleep), after the test waits for the settled page (job 363: `SettingsPanelTests.Appearance_Click_SavesMovesPressedAndAppliesTheme`).
    A test that opens a note and then compares folder snapshots first calls `DesktopFixture.WaitForRecentWrites()`,
    because opening a note writes `recent.json` on a pool thread. It then takes both snapshots with
    `SnapshotUnderIndexGate` (`syncFirst: true` before, `syncFirst: false` after; job 1064).
    A test that renders `Main`, opens or closes a page and then looks at the files of the data folder, or compares the
    bytes of `settings.json`, first calls `LayoutSnapshot.WaitSaved(cut)`, or takes its snapshots with
    `LayoutSnapshot.Take`: the page change saves the layout in the background, through a temp file next to
    `settings.json` (job 1165). The wait comes before the first read, the "before" snapshot included: a save that ends
    between two reads changes the second one.
    So a test that compares files waits for every background write that could still run, before both snapshots (job
    1167): `OutlookSettled()` first when it reads Outlook (each read ends with a refresh that syncs `context.db`), then
    `ReloadsSettled()`, `WaitForRecentWrites()` after opening a note, and the saved layout. A snapshot that holds
    `context.db` is taken with `SnapshotUnderIndexGate`, or with `LayoutSnapshot.TakeUnderIndexGate` when it leaves the
    saved layout out; wait for the layout before the gate is taken, never inside it. A save that renders nothing when
    it ends (the sidebars) is polled on disk with a bounded `SpinWait.SpinUntil`, as in `FocusModeTests`.
  - **Speed tests count work, not time** (job 1167): a test that proves that hostile input stays cheap counts the steps
    the code took and compares them with a number written in the test, as
    `CalendarStoreTests.Day_HostileRules_FastAndReadable` does with `RecurrenceBudget.Used`; a busy machine then changes
    nothing. The existing `ScaledTiming` checks ([docs/release.md](release.md), Tests under load) are the exception that
    stays.

## Looking at the real app without your own data

`CONTEXT_DESKTOP_HOME=<folder>` starts the desktop app on that folder (job 1173, `DesktopHome`). Keys, licences,
Outlook, Verdict, system-wide shortcuts, notifications, updates and other graphs are off (`OutsideParts`) and the title
is `Context (test folder)`. Not everything outside the folder is off: file dialogs, the clipboard and opening links or
files still work on a click, and git, backup and screenshot folders or a calendar link named in the test folder's settings
are used. That link and page titles use the network, without cookies or sign-ins. A folder that can't be used, or an
empty value, gives a message and exit code 1.

- Always give it a new folder from `mktemp -d`, with made-up notes: never a copy of your own folder and never a link.
  On Windows the folder must not be on a `subst` drive: Context can't tell that such a drive letter is another name for
  a folder of yours. A drive letter mapped to a network share is refused.
- Run `dotnet build` first: a build from before job 1173 ignores the variable and opens your own folder.
- From the repository root, start it and keep its pid. `settings.json` picks the theme (`light`, `dark`, `preset:dim-cream`):

  ```sh
  folder=$(mktemp -d)
  echo '# Plan' > "$folder/Plan.md"
  echo '{"appearance":{"theme":"dark"}}' > "$folder/settings.json"
  CONTEXT_DESKTOP_HOME="$folder" src/Context.Desktop/bin/Debug/net10.0/Context.Desktop &
  pid=$!
  ```

- `lsof -p $pid` must list nothing in your own Context, Verdict or SuitePro folder; if it does, quit at once.
- Wait until the window is there with the title `Context (test folder)`. If it says just `Context`, quit at once.
- Get the id of that copy's window. It prints nothing while there is no window; take no picture with an empty id:

  ```sh
  window=$(swift - "$pid" <<'SWIFT'
  import CoreGraphics
  let pid = Int(CommandLine.arguments[1])!
  let all = CGWindowListCopyWindowInfo([.optionOnScreenOnly], kCGNullWindowID) as? [[String: Any]] ?? []
  let own = all.first { $0[kCGWindowOwnerPID as String] as? Int == pid && $0[kCGWindowLayer as String] as? Int == 0 }
  if let id = own?[kCGWindowNumber as String] as? Int { print(id) }
  SWIFT
  )
  ```

- Take the picture of that window only (`screencapture -x -l "$window" picture.png`), then quit only that copy:
  `kill $pid`. macOS refuses the picture (`could not create image from window`) until the terminal may record the screen;
  only you grant that.
- Take a new folder for each picture: a copy ended this way shows the crash hint at its next start.
