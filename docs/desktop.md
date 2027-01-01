# Desktop layout

Read this before you change anything in `src/Context.Desktop/`: how the app is wired, its state, watcher, actions and components; then read the `desktop-*.md` file for the area you touch.

## Desktop project

- `src/Context.Desktop/`: the desktop app (`Microsoft.NET.Sdk.Razor`, `WinExe`, references `Context.Core`
only, never the command-line project; components and classes in `namespace Context`). `Program.cs` only wires
things up (stores built like `Cli`'s, Photino window `Context` 1100x750, dev tools
only in Debug). Minimum size (job 836): once the window exists, `Program.cs` sets a 480 x 360 client minimum
(`WindowMinimum.ClientWidth`/`ClientHeight`; `WindowMinimum.Outer(frameWidth, frameHeight, scale)` adds the frame to
the scaled client, rounded up) through `SetMinSize`; `WindowFrame.Windows(handle)` reads the frame and DPI with
`GetWindowRect`, `GetClientRect` and `GetDpiForWindow`, `WindowFrame.Mac()` asks `+[NSWindow
frameRectForContentRect:styleMask:]` (titled, closable, miniaturizable, resizable; 480 x 388 on macOS 27); any failure
keeps Photino's default. App icon (job 284; since job 663 a closed black book with a slanted back cover, a white page block with three page lines and a magenta bookmark, inside a white gap and a black outline; since job 670 without the white tile, on a transparent background, scaled up to fill the icon, with a thin white ring round the black outline; since job 687 redrawn from the user's Gemini picture as a simple closed book turned 10° counter-clockwise: a `#222222` cover with a rounded spine, a white page block on the right with two page lines and a magenta bookmark with a V notch, in eight paths; the reference is kept, scaled to 512 px, as `Assets/book-icon-reference.png`, which is not content and that nothing reads): `Assets/` holds `context-icon.svg`, its dark variant `context-icon-dark.svg` (nothing picks the app icon by theme yet, so no icon file is made from it and it doesn't ship) and the committed `Context.icns`/`.ico`/`.png` made from it by `Assets/make-icons.sh` (macOS only, never run by the build; see `Assets/README.md`); the three are content in the output and publish folders, `Context.ico` is the `ApplicationIcon` and `vpk pack --icon`, `macos-app.sh` copies `Context.icns` to `Contents/Resources/` (`CFBundleIconFile` `Context`), and `Program.cs` calls `SetIconFile` with `AppIcon.File(AppContext.BaseDirectory, OperatingSystem.IsWindows())` (`.ico` on Windows, else `.png`; null or a Photino failure keeps the default icon). Running icon in the accent (job 663): `Assets/Context-base.png` (the icon without the bookmark) and `Assets/Context-bookmark.png` (the bookmark's coverage in its alpha) are content too, made by `make-icons.sh` so that the fuchsia accent gives `Context.png` back within 8 per channel (the tests allow at most three pixels where sips' scaling overshoots past the bookmark's pink; the job 687 render has none); `AppIcon.Layers` reads them (null on any failure or a size mismatch) and `AccentIcon.Compose` paints the theme's accent (`AccentIcon.Accent`: the theme's checked `accent`, else its card set's (the Dim Cream preset's `#9f362d`), else its base's built-in one) through the bookmark over the base, in memory (`IconPng` reads and writes the PNGs, `AccentIcon.Ico` makes 16/32/48/256 px PNG entries by an alpha-weighted area average). `Main.razor`'s `ApplySavedTheme` calls `IAppIcon.Show(accent)` for the saved theme only (at start and after a save, never for a preview); a failure is caught and changes nothing. On macOS `MacDockIcon` sets `NSApplication.applicationIconImage` through the Objective-C runtime (on the UI thread via `PhotinoWindow.Invoke`; the Dock goes back to the bundle's `Context.icns` when the app quits); elsewhere `WindowAppIcon` writes `<app folder>/.desktop/app-icon.ico` (Windows) or `.png` (in the app folder, next to the open requests, whatever graph is open; job 666) through a new temp file (`PrivateFile.Write`) moved over the old one and calls `SetIconFile` with it, the one file written because of rendering the theme. Both skip an accent already shown and run off the UI thread. `Program.cs` registers the icon before the window exists, so it gets the window through a getter. Tests use `FakeAppIcon` (in `DesktopFixture`); no test names the real two.
The editor file layer (PR #7): `JournalDirectory.cs` (a verified note directory held by handle, with its native
calls), `JournalDirectory.Listing.cs`, `JournalDirectory.Mutations.cs` (create, move and remove by handle) and
`JournalDirectory.Edit.cs` (`NoteFileEdit` for the editor: observed entries, undo, retirement and recovery
locations), over Core's `NoteFileEdit.cs` and `NoteReference.cs`. The journal (job 476): `JournalPanel.razor`,
`JournalFiles.cs` (the journal's bound directories), `JournalNoteLink.cs` (a listed note bound for the editor),
`JournalOutlook.cs` (the journal's Outlook status and days), `wwwroot/journal.js`, and Core's `Journal.cs`
(see [journal.md](journal.md)). `wwwroot/keys.js` (job 948, `ContextKeys.prevent/release` through
`EditorInterop.PreventKeys`/`ReleaseKeys`) prevents the browser default for the keys a list handles itself on one
element: the `DayPicker` grid and the search page's results.
Graphs (job 666, see [graphs.md](graphs.md)): `Program.cs` builds `GraphRegistry` on the app folder
(`NoteStore.DefaultFolder()`, or the folder of `CONTEXT_DESKTOP_HOME` in a test start: `DesktopHome`, `OutsideParts`,
[testing.md](testing.md)) and calls `GraphStart.TryOpen()` before any store is built. `StartData(GraphResolution)`
builds the stores, `DesktopState` (with `Graphs` and `ActiveGraph`), `DesktopActions`, the migrations, timers,
`DataWatcher`, the screenshot watcher and `OpenRequestWatcher(appFolder)` on the graph root, and its owned objects are
disposed after `app.Run()` (`GraphData`); `StartHotkeys` registers the hotkeys. `DesktopState` and `DesktopActions` are
registered through factories that read the started `GraphData`. On success `StartData` runs before the window; on a
failure the window shows `GraphPromptView` (`App.razor` gate, `PhotinoGraphPrompt`; in the window because Photino
has no window for a native message box before `app.Run()` and exits when its first window closes; both components
skip `Changed` once disposed and catch a failed fire-and-forget render), a `Task.Run` waits for
`GraphStart.Ask`, then `Quit` closes the window or `Open default` runs `StartData`, sets the title and starts the
hotkeys on the window's thread and opens `Main`; an exception there goes to the crash log as `graph-start`. The crash
log, the `DesktopStartup` lock, `OpenRequestWatcher`, `UpdateLog` and `NotifyLog` (job 945) stay on the app folder.
The title is `GraphStart.Title(name)`.
`CloseGuard.Close()` saves unsaved edits (like the window's close) and then closes.
On Windows (job 619) `RenameNew` opens the entry under the source folder handle with DELETE access, checks its
identity and renames that handle with `NtSetInformationFile` (`FileRenameInformation`, target folder handle as
`RootDirectory`, no replace), never a path; tests hook `[ThreadStatic] BeforeRenameStep` (leaf, `"open"` or
`"rename"`), called only on Windows.
`LinkRenamePlan.cs` (job 206) works out, read-only, which plain notes a rename's link rewrite
changes (for `DesktopState.LinkUpdateCount` and `DesktopActions.RenameNote`). `DesktopState` builds a `DesktopSnapshot` (`Failed`, `Today`, `CurrentView? Current`,
`Todos`, `Notes`, unreadable flags, `Folder`) off the UI thread with `Refresh()` (one at a time; requests during a run
coalesce into one more run) and raises `Changed`; `Tick()` refreshes when the day changed or 5 min passed.
`DataWatcher` (one `FileSystemWatcher` with subfolders, `IsRelevant` filter: the top-level files as before, plus
a `.md` at any depth except under a folder starting with `.` or under the top-level `calendar/`, the top-level
`todos-archive.json` (job 361), and the top-level
`settings.json` (job 207: saved searches edited outside the app; any case, not in a subfolder), and a `.json`
directly in the top-level `themes/` whose name doesn't start with `.` (job 579: a theme file edited, added or deleted
outside the app, so the chosen theme and the Settings list follow); 300 ms
debounce, 30 s tick timer; never creates the folder) calls them. Components (`App`, `Main`, `TodoPanel`, `TodoDialog`, `AllTodosPanel`, `NotesPanel`, `TagsPanel`, `PeoplePanel`, `LinksPanel`, `OutlinePanel`, `DayAppointmentsPanel`, `AppointmentPanel`, `PersonPanel`, `ItemPanel`, `ReviewPanel`, `TriagePanel`, `MailDigestPanel`, `ToReviewPanel`, `SimilarPanel`)
inherit `StateComponent`, which injects the state and `DesktopActions` (internal types can't be
public parameters). Job 936: `StateComponent.Disposed` is set first in `Dispose`; `Reload` then asks for no render, and `RenderLoaded()` (which `TagsPanel` and `LinksPanel` call after their awaited load) calls `StateHasChanged()` only while not disposed, counting each skipped render in the per-component `SkippedRenders` for tests (Blazor ignores a render of a disposed component silently). **Status bar (job 455):** every feedback message (the result of a save, share, move, copy, setting change or failed action) goes to the one `StatusBar` singleton (`StatusBar.cs`, also injected by `StateComponent` as `Bar`; tests use `DesktopFixture.StatusBar`): `Show(text, css)` / `Show(lines)` replace the shown message (all text through `DesktopText.OneLine`) and return its id, `Clear(id)` and `Update(id, "", css)` empty the bar only while that id is still shown (so one panel never clears another's newer message), `Restore(id, before)` puts back the editor's previous message after a save refused as Busy. `ShowRecovery(text, css, paths)` shows a recovery warning (an `ActionResult` with `HasRecoveryDetails` or `PlainHistoryLeft`, from `Main`/`NoteEditor.ShowStatus`): it joins the open warnings, newest first, above the ordinary message, empties that message and stays until `CloseWarning(id)` (its x, `button.recovery-close`; the focus then goes to the x of the next older warning, else to the one above, else to the layout); no message method touches the warnings (job 1148, [decision 756](decisions/756-recovery-warnings-stay-until-closed.md)). `footer.status-bar.recovery` takes only the height it needs, up to half the window, where `.recovery-warnings` scrolls and the ordinary line stays visible. Each `p.main-status.recovery-status` wraps in full (`white-space: pre-wrap`, so consecutive spaces in a path stay as on disk (job 618), and `overflow-wrap: anywhere` for long lines) and takes focus (`aria-describedby` names its `RecoveryPaths` summary when there are paths), and `RecoveryPaths` lists its paths (`RecoveryPathList`) below it. The warnings have a live region of their own outside the footer, `.recovery-announcement[role=status]`, there from the start; it is not atomic and adds one element per warning, so only a new one is read. `StatusBarView` (rendered once by `Main`, outside `.layout` and the snapshot branches) draws `footer.status-bar` with `p.main-status.cut[role=status]` (`title` = full text; a multi-line message is one `span.line.cut` per line); in `app.css` the `app` element is a flex column: the footer is in flow, at least `--status-bar-height` high, and `.layout` takes the rest. In focus mode (job 659, `Focus` from `Main`) the footer is `hidden` unless a recovery warning is open or it shows a red message or line, an open Undo offer or an undo's result, and `.layout` then takes the bar's row too. The panels' own result lines (`*-result`, `p.status`, `p.triage-status`, the copied line, the todo `p.result`) are gone. Lines that stay in their panels: `Loading…`, empty states, `Can't read …`, usage hints, `import-result`, `update-mode`/`update-last`, `pro-state`, `decision-clash`, `role=alert` lines and `CrashHintBar`. `DesktopActions` (with `ActionResult`: `ActionKind` `Done`/`Refused`/`Failed`, `ActionReason`,
raw text) is the only write path: it never throws, runs one action at a time (a second one is `Busy`; only `SetSplit`,
the split view's own save, and an action wait for each other, job 1158), refreshes the state after a change and has the test
hook `BeforeWrite`. `CompleteTodo(todo)` completes `todo` through
`TodoStore.Complete(todo, today, out next, out wasActive)` (no question since job 1077; today from the local clock;
`ActionResult.NextDue` holds the next todo's due date for a recurring one); it is refused with
`The todo list changed. Nothing was done.` when the stored todo is gone or its text or due date differ from `todo`
(job 940).
**Undo of a Done (job 1077):** a Done of `CompleteTodo`/`CompleteNoteTodo` carries `ActionResult.Undo` (`DoneUndo`:
the todo as it was, the next one and the written log line, in memory only). `TodoPanel.ShowDone(bar, result)`, shared by
the three todo lists and `/done`, passes it to `StatusBar.ShowDone(text, css, undo)`, which opens `StatusBar.Offer` for
`UndoPause.Pause` (10 s, `IUndoPause`; tests use `FakeUndoPause`). A newer Done replaces the offer, another message
doesn't; when the pause ends only the offer goes. `StatusBarView` draws `button.undo-done` (`aria-label`
`Undo: <text>`; it reads `Undo`, or `Undo: <text>` once another message is shown) and announces the offer in
`p.undo-announcement[role=status]`. The button and the palette's `/undo` run `Main.Undo` (one at a time) ->
`DesktopActions.UndoDone(undo)`: `TodoStore.Reopen` or `NoteTodos.Reopen`, then `DoneLog.RemoveLastLine`. Done shows
accent `Reopened: <text>`, plus `The next todo changed, so it stayed.` and `The done log line stayed.` when they apply
(`StatusBar.ShowUndone`, kept 10 s in focus mode). Refused as changed or gone: nothing written, red text, the offer
ends. Busy or a failed write: red text, the offer stays for the rest of its 10 s. When the ticked row or the focused
button goes away, the focus goes to `.layout` (`OnTicked`, `OnButtonGone`). Ticks in the note editor and `context todo
done` have no Undo.
`AddTodo(text, due, repeat?, time?)`. **Reminders** (job 178): `AutoReminders()` (through `Run`; job 986: after the
todos it raises the Teams call notifications and refreshes once only when it offered a call, see
docs/desktop-features.md#teams-calls) reads
`DueReminders` with the injected local clock, calls `MarkNotified` once, then `INotifier.Show("Context",
"<HH:mm> <one-line text>")` per marked todo, or one `Show("Context", "<n> todos are due.")` for more than
`MaxSingleReminders` (3); a throwing `Show` is swallowed (the todo stays notified), a bad `todos.json` is Failed
with no write and no `Show`, nothing due writes nothing. `DesktopActions` takes the notifier as its last
constructor argument; `Program.cs` passes `SystemNotifier` (macOS: `/usr/bin/osascript` with a fixed `on run argv`
script, title and body as argv; Windows: `powershell.exe` under `Environment.SystemDirectory`, `-NoProfile
-NonInteractive -EncodedCommand` of a fixed script that reads the text from `CONTEXT_NOTIFY_TITLE`/`BODY` and builds
the toast through XML text nodes; no shell, no window; text one line, at most 200 chars, never starting with `-`;
every failure swallowed). Job 945 (#221): `Show` returns right after the start; a background `Watch` (never awaited)
waits at most `SystemNotifier.HelperTimeout` (10 s, a constant, not a setting) for the helper, kills a hung one with
`Kill(entireProcessTree: true)` (a throwing kill swallowed) and disposes it in every case; a failed start, wait or
kill and a timeout call the injected log at most once per notifier with one fixed line (`SystemNotifier.LogLine`, no
todo text), and the todo stays notified (no retry, no second `Show`). The seam is `IHelperRunner`/`IHelperProcess`
in `SystemNotifier.cs` (the real `ProcessHelperRunner` there too); `Program.cs` builds one
`new SystemNotifier(notifyLog.Write)` per app run, outside `StartData`, on `NotifyLog` in the app folder
(`docs/desktop-features.md`). `TodoPanel`'s entry row has `<input type="time" class="todo-time" aria-label="Due
time">` (empty, cleared after a Done add) and a timed row a grey `span.time` after the date; `/todo <date> [HH:mm]
<text>` in the palette (a bad time or no text: red `Type /todo <yyyy-MM-dd|today|tomorrow> [HH:mm] <text>.`).
Note actions: `CreateNote(title)` (`NoteStore.Create`; invalid: Refused/`Invalid` with the `ValidateTitle` text;
existing: Refused/`Exists` `Note <name> already exists.`; else Failed `Can't create that note. Nothing was done.`),
`RenameNote(name, newTitle, confirmation)` (`NoteStore.Rename`; same name: Done/`Unchanged`, no refresh; same
invalid/exists texts; gone: Refused/`Missing` `<name> no longer exists. Nothing was done.`; job 206: `LinkRenamePlan`
first finds the plain notes whose links `NoteLinkRewriter` would change, a failed round trip is Refused/`Invalid`
`Links to <old> can't be written with the name <new>. Nothing was renamed.`, and with notes to change and no
confirmation Refused/`NotConfirmed`, both writing nothing; then the note is renamed and each note is read, rewritten
and saved through `SaveIfUnchanged(..., HistoryStore)` (a version always kept), up to 3 tries on changed on disk; job 353:
a first line `# <old name>` of the renamed note (`NoteTitleLine.Rewrite(text, oldName, newName)`, Core, pure: the
editor's `titleSplit` rule, a leading U+FEFF skipped and kept, `\r` kept; the new full name when it matched the full
name, a meeting note's new shown title (`MeetingNote.ShownTitle`) when it matched the old one, else the new last
segment; same instance when nothing changes or case-only) becomes the new name in the same
save as its own link rewrite, else in one save of its own (never counted, no confirmation; a failed one leaves the
line, the rename stays Done); a sensitive note's open text is rewritten in memory before sealing; `MoveNote` and
case-only renames never touch it, and `NoteStore.Rename` (CLI) keeps the bytes unchanged; Done
`Renamed to <new>.`, `Renamed to <new>. Updated links in <n> notes.` or Done/`LinksLeft` `Renamed to <new>, but links
in <k> notes couldn't be updated: <up to 3 names>[ and <m> more].`; `ActionResult.Name` is the new full name; one
refresh. `DesktopState.LinkUpdateCount(name, newTitle)` gives that count read-only (0 for same, case-only, invalid
or taken names); Main asks `Rename <old> to <new>? Links in <n> notes will be updated.` (`Rename`, focus on Cancel;
Cancel/Esc keeps the name field) when it is above 0. Job 947: `DesktopState.LinkUpdateNotes(name, newTitle)` gives
the names behind that count (raw, read-only, `[]` on any error; `LinkUpdateCount` is its count), and the question
passes them back as `RenameNote(name, newTitle, confirmation, shown)`. When `confirmation` and `shown` are both
given and the plan's notes, rebuilt after the `Invalid` check, are another set (ordinal), the rename is
Refused/`LinksChanged` `The links changed since the question. Nothing was renamed.` (`DesktopActions.LinksChangedText`)
before anything is written (no rename, link, history version or recent/pinned/outline change), with the new names in
`ActionResult.LinkNotes` (`null` for every other result); an emptied set counts as a change too. Without `shown`
there is no set check, and with no confirmation it stays `NotConfirmed`. Main then shows the question again as a new
dialog (`@key` on a counter, focus on Cancel again) with the new count and the red status line, and keeps the name
field; there is no retry limit), `DeleteNote(name, confirmation)` (no
confirmation: `NotConfirmed`; `NoteStore.Delete`, the whole subtree), `CreateSubpage(parent, title)`
(`NoteStore.CreateChild`; Done text is the full name; the `CreateNote` texts, a missing parent `<parent> no longer
exists. Nothing was done.`, too long `A note's full name can be at most 400 characters.`, below `calendar`
`<parent> can't have subpages. Nothing was done.`), `CreateLinkedNote(target)` (job 233: the note part of
`NoteLinkParser.Split(target)`, trimmed, one trailing `.md` dropped, split at `/`, each segment trimmed and normalized;
every segment through `ValidateTitle` and the 400-character full name, else Refused/`Invalid` with that text; a
top-level `calendar` parent Refused/`Invalid` and a sensitive top-level parent Refused/`Locked`, both
`<parent> can't have subpages. Nothing was done.`, checked before any write, no key-store call; an existing note,
any case, Done/`Unchanged` with its name; else each missing parent through `Create`/`CreateChild` (`# <title>\n`,
existing ones reused with their spelling) and the note; a failed write Failed `Can't create that note. Nothing was
done.`, parents made before it stay; Done text is the full name; job 1170: with `whole: true` the name
is the whole target, `#` included, by the same rules), `CheckLinkedNote(target)` (job 1170: for a target with a `#`,
read-only and with no key-store call: the note that exists by now, else the allowed full names of the whole target and
of the part before the `#`, else the red line), `MoveNote(name, newParent)` (`NoteStore.Move`; the parent is
matched through `TryFind` only, unknown: Refused/`Missing` `No note called <parent>. Nothing was moved.`; under
itself: `A note can't move under itself or one of its subpages. Nothing was moved.`; already there:
Done/`Unchanged`; Done text is the new full name) and `OpenExternally(name)`, which never writes or refreshes: it
resolves `name` through `TryFind` and calls `INoteLauncher.Launch(path)` once, only when the path is `.md`, inside
the root (`NoteStore.Contains`) and a regular file (no symlink/reparse point; off Windows `RegularFile.IsRegularPath`
checks the type on a non-blocking, no-follow open, so an empty note is launched and a FIFO or device is refused
without blocking (job 939); on Windows an empty file is launched and any other must be seekable), else Refused `Can't open <name> in another app.` (Failed with the
same text when the launcher throws). `DesktopActions` takes the launcher in its constructor; `Program.cs` passes
`ShellNoteLauncher` (`Process.Start` with `UseShellExecute = true`, the path as `FileName`, no arguments).
`ConfirmDialog` (in-window `role="dialog"` overlay, focus on `Cancel`, Esc cancels, `Busy` disables it; job 1170:
optional `SecondLabel`/`OnSecond` for a second confirm button before Cancel, and `WrapLabels` for button texts with a
note's name) is the only creator of a
`Confirmation` (public sealed, internal constructor), which destructive actions require. The desktop shows no todo
numbers (not in `TodoPanel`, not in the `Due` table): `TodoPanel` shows each todo as a line with a
checkbox, date and text (a person mention in the text is a `mention` button, job 159); ticking the box completes the
todo at once (job 1077: no question; a refused tick draws the box unticked again), and the status bar shows `Done: <text>`
(accent), `Done: <text>. Next due yyyy-MM-dd.` for a recurring todo, or the fixed red text. A recurring todo has a
grey `span.repeat` after its text (`TodoRepeat.Label`, same `title`). The palette's `/done` completes the same way.
Job 590: a row is two lines,
`div.todo-line` (no `<label>` since job 1089: only the checkbox, named by its `aria-label`, ticks) > `input.done`, an
empty `span.tick` (`aria-hidden`; a tick over the checked box, `--on-accent`) and
`span.todo-body` with `span.text.cut` on top and a grey `span.todo-meta` below (one line, overflow cut): `Overdue`
(`span.overdue-label`, accent, only before today), `span.date` (grey whatever its class), `span.time` (accent when
overdue), `span.repeat`, the meeting (`.todo-meeting`, `.meeting-hint`) or `button.todo-note`. Job 657: the plain and
waiting lists are each sorted by `TodoFocus.Order` (active, high, normal and note todos, low; stable). A stored todo's
row is `li.todo` (`li.todo.active` when active) with `div.todo-line` then `span.todo-actions`: `button.todo-start`
(`type="button"`, `Start`, or `Stop` when active) and `select.todo-priority` (`aria-label="Priority"`, options
`high`/`High`, empty/`Normal`, `low`/`Low`; ringed with the checkbox focus group). An active row's meta line starts
with `span.active-label` (`Active`, accent). A note todo's row has no actions. Both go through
`Actions.SetTodoActive`/`SetTodoPriority`, never tick the box or open the dialog, and are disabled while any action
runs or the done dialog is open; a todo gone since render shows the red `TodoChangedText` (`The todo list changed.
Nothing was changed.`), an unreadable file `TodosUnreadableText`, a failed or locked write `TodosWriteFailedText`, and
the select falls back to the stored value.

**Todo details (job 1089):** a click on a row's text (`span.todo-body`; its mention, note and meeting buttons stop their
click) or Enter on its checkbox (Space ticks) opens `TodoDialog` in `TodoPanel`, `AllTodosPanel` and
`MeetingTodosPanel`, not while one of the panel's changes runs and not while details are already open (Shift+Tab reaches
the rows behind the dialog; the open todo and what is typed stay). The checkbox names the key in `aria-keyshortcuts`. A
done series row opens on the key press, whose default it prevents, so Space doesn't scroll the page. The panel keeps the
`TodoDetails` (a `TodoItem` or a `NoteTodo`) it was opened with, so a reload never drops what is typed.
`div.todo-dialog` (`role="dialog"`, `aria-label` `Todo details`) shows the whole text wrapped (`p.todo-dialog-text`,
`SafeText.Clean`, follows the typing), then `dl.todo-dialog-details`: time, repeat, meeting (title and start), created
and, for a done todo, done (local `yyyy-MM-dd HH:mm`), `None` when absent. An open stored todo has
`input.todo-dialog-edit` (one line) and `input.todo-dialog-due`, each under a visible label, `Save` and `Cancel`; Enter
in a field saves (a held Enter doesn't). `Actions.EditTodo(shown, text, due)` trims a changed text and refuses an empty
one (`EmptyTodoText`) or one over `MaxTodoLength` (`TodoTooLongText`; a stored longer text that isn't changed is fine)
and a todo that was edited, ticked, tied or removed meanwhile (`TodoEditChangedText`); a date that can't be read is
`TodoDueInvalidText`. The red line (`role="alert"`) stands in the dialog, which stays open with what was typed. A text
field left alone saves the stored text as it is, control characters and line breaks included. A done todo and a note
todo are read-only with `Close`; a note todo shows its due date and note, and `Show in note` closes the dialog and
raises `OnShowLine((Note, Line))`, which `Main` opens at that line with the unsaved-changes check. Esc, `Cancel` and
`Close` write nothing; while a save runs the buttons are disabled and Esc does nothing. The focus starts in the text
field (on `Close` when read-only), and after every close but `Show in note` the panel raises `OnTicked`. Keys pressed in
the dialog don't reach the window's shortcuts. The date field's `value` stays the first one on purpose: the web view
reports a half-typed date as empty, and writing that back would clear it.
Job 675: a note todo with sub-bullets (`NoteTodo.Children`) shows them under its row in `TodoPanel`, `AllTodosPanel`,
`PersonPanel` (Todos in notes) and on a `BoardPanel` todo card, through `TodoChildren.Render(children)` (a static
`RenderFragment` in `TodoChildren.razor`, since the Core type is internal and can't be a component parameter): a
`ul.todo-children` with one `li.todo-child` per child, each holding `span.todo-child-text.cut` (`DesktopText.OneLine`,
full text in `title`) and its own children in a nested `ul.todo-children`. It sits inside the row's `li` after the
`div.todo-line` (no handler is bound on it, so clicking a child does nothing), on a card right after `span.board-todo`;
a todo without children renders exactly as before. CSS: grey 12px text, 28px first indent and 16px per deeper level,
the row wraps so the list takes the full width.

**Title bar (job 583):** `ITitleBar.cs` (`Active`, `RightInset`, `CaptionHeight`, `Apply(CaptionPlan)`; `NoTitleBar`
does nothing), `CaptionLayout.cs` (`TitleBarLayout.TryParse` reads the page's report with size limits;
`CaptionLayout.Plan` turns it into drag strips and button colours; pure, tested in `CaptionLayoutTests`) and
`WindowsTitleBar.cs` (compiled for the Windows target only and the one source file that names the Windows App SDK: after
Photino creates the window it makes a `DispatcherQueueController` on the UI thread, extends the content into the title
bar of the window's `AppWindow` (tall, 48 DIPs), and sets the caption regions with
`InputNonClientPointerSource.SetRegionRects` and the button colours on that thread; any failure in setup leaves it
inactive and the window as before). `Program.cs` registers `WindowsTitleBar` on Windows and `NoTitleBar` elsewhere;
`EditorInterop.StartTitleBarAsync` and the `[JSInvokable] OnTitleBar` link the page's `titlebar/titlebar.js` (see
docs/desktop-pages.md, Top bar), and `Main` applies each changed plan once. Tests use `FakeTitleBar` (registered by
`DesktopFixture`).

- Placeholders (job 799): `app.css` sets `::placeholder { color: var(--grey) }` for the shared text, date, time, search and password fields, so the placeholder reaches 4.5:1 on `--background` in Light, Dark and Cream (`PlaceholderContrastCssTests`); textareas and the editor are not covered.
