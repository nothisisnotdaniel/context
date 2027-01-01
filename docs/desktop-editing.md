# Desktop: editing, meeting and daily notes, day end and briefing

Read this before you change the note editor, auto save, meeting or daily notes, the day's end or the morning briefing.

## Editing

**Editing:** clicking a note name (`NotesPanel` button), a link or `/open` in the palette shows `NoteEditor` in the
main region (`Main` keeps the open name; a dirty editor saves first, job 203, and asks `Discard changes to <name>?`
only when that save failed). `NoteEditor`
reads through `DesktopState.ReadForEdit` (`NoteStore.ReadForEdit` -> `EditableNote`: text with `\n`, raw-byte
SHA-256 `Version`, CRLF and BOM flags; job 271: `HadCrlf` is the most common ending (a tie goes to the first
break), `LineCrlf` one flag per `\n` for a mixed file, `null` when uniform; `LineEndings.Read`/`Apply` is the one
place for endings, used by `NoteStore` and `SensitiveSession`: lines `TextDiff.Lines` marks `Same` keep their
ending, added lines and a `TooDifferent` diff get the majority), mounts the page editor through `EditorInterop`
(the only class that touches
`IJSRuntime`; `[JSInvokable]` `OnTag`/`OnLink`/`OnPerson`/`OnAttachment`/`OnWebLink` only navigate (`OnWebLink` raises `WebLinkClicked`, `NoteEditor.OnOpenWebLink`), `OnDrop` only raises `FilesDropped`, `OnChanged` only raises `Changed`, `OnCollapsed` only raises `CollapseChanged` for a valid path list (job 587; `Main.SaveCollapsed` stores it through `Actions.SetCollapsed`, never for a sensitive note; see desktop-editor and storage)) and saves through
`DesktopActions.SaveNote` -> `NoteStore.SaveIfUnchanged` (unchanged text writes nothing; version re-checked before
the move; per-line endings and BOM kept, `saved` has the flags of the bytes written; temp file mode `0600`).

## Auto save

**Auto save** (job 203): `view.js` calls `OnChanged` on every
`docChanged` transaction; each `Changed` restarts the pause (`IAutoSavePause`, real `AutoSavePause.Pause` = 1 s,
tests `FakeAutoSavePause.Elapse()`), and when it elapses a dirty editor saves. `NoteEditor.SaveAsync(bool auto)` is
the one save path, serialized by a `SemaphoreSlim` (cancels the pending pause, waits for a running save): grey
`Saving…`, then grey `Saved.` (auto) or accent `Saved <name>.` (the save key, default Ctrl/Cmd+S,
see docs/key-bindings.md; `/save`; `LockOpen`); a
refusal or failure shows its red text, keeps the text (no remount) and starts no new save without a new edit; an
auto save refused as `Busy` restores the previous status and waits for the next pause. Job 1181: after a
save refused as `SecondTemplate` no auto save runs while the text still declares a daily template (the red text
stays, and a skipped save, also the one before leaving the note, shows it again); an edit that drops or changes the line saves after the next pause, and an explicit save always tries.
After `Done` the editor is
marked clean only through `ContextEditor.markCleanIf(element, markdown)` (compare and mark in one JS turn), so text
typed during a save stays dirty and saves after the next pause. The pause is cancelled on reload, `ShowSavedAsync`,
an explicit save and dispose; an unedited note is never saved. `SaveFirstAsync()` (true when nothing unsaved is
left) is what `Main` calls before leaving the note (`KeptUnsaved`: `RequestOpen`, mentions, `/today`, `/briefing`,
`/meeting`) and before every `Save <name> first.` refusal; the source rule that only bound handlers call a method
that calls `Actions` exempts exactly `SaveFirstAsync`/`AutoSaveAsync` -> `SaveAsync`, and `SaveAsync` counts as
bound only through the bound key handler `Save` (`NoteEditor.SaveKey`, default Ctrl/Cmd+S, see docs/key-bindings.md).
Window close: `Program`'s
closing handler asks the singleton `CloseGuard` (wired by `Main` through `Attach`/`Detach`, `HasUnsaved` read
without the dispatcher): with unsaved changes it cancels the close, saves first asynchronously and closes once
through the window thread (`PhotinoWindow.Invoke`), or shows `Discard changes to <name>?` (Discard closes, Cancel
keeps the window). A close while the save runs starts nothing; once the save has failed, the next close saves and asks
again, even right after Cancel (job 1167). When that save throws (job 616, for example the page's `getMarkdown` call
fails), the guard calls `Attach`'s fourth callback: `Main.ShowCloseSaveFailed` has the editor show the fixed red
`Can't save <name>. The window stays open.` (`DesktopActions.CloseSaveFailedText`, never the exception's message) in
place of its `Saving…`; the window stays open and the next close tries again.
`DesktopActions.SaveNote(opened, text, auto)`: an auto save keeps a history version only when the note has none or
its newest is at least `AutoVersionGap` (5 min, history clock; `NoteHistory.KeptWithin`). While the page's editor
differs from the saved text, a
`span.dirty-dot` (`role="img"`, `Unsaved changes`) shows right after the note title: the page calls
`EditorInterop.OnDirty(bool)` only when that state flips (`DirtyChanged`), a `Done` save and a reload clear it, and
it is display only (every decision still asks `IsDirtyAsync`). Tag, note-link and mention chips are no tab stops
(job 644; `chipDom` in `schema.js`: `tabindex="-1"`, role `button` / `link`, a `:focus-visible` ring in
`editor.css`); Enter with a chip node-selected (arrowed onto) opens it, and a bare Enter on a chip focused by a click
(`opensChip` in `view.js`) calls the same `OnTag` / `OnLink` / `OnPerson` as a plain click (a click with Cmd,
or Ctrl outside macOS, opens in the split view's other pane, [split-view.md](split-view.md)); every other key on a
focused chip reaches no keymap. A held Enter opens the chip once (job 937): its auto-repeats (`event.repeat`) open
nothing, on a focused and on a node-selected chip. The Tab rule is in [desktop-editor.md](desktop-editor.md). Open and save both stop at
`NoteStore.MaxEditBytes` (5 MB of plain file bytes, read through `BoundedFile`): a bigger or non-seekable note can't
be opened (`Can't read <name>.`), a save that would be bigger is refused, and a file that grew past it counts as
changed on disk. New components are styled
in `app.css`; `editor.css` holds only `.note-editor-body` and ProseMirror's own classes. `TagPanel` lists `DesktopState.NotesWithTag`. `CommandPalette` (default Ctrl/Cmd+K,
see docs/key-bindings.md) ranks
`/board`, `/briefing`, `/capture`, `/decisions`, `/done`, `/donelog`, `/export`, `/find`, `/focus`, `/glossary`, `/import`, `/journal`, `/meeting`, `/new`, `/open`, `/review`, `/save`, `/search`, `/settings`, `/share`, `/similar`, `/standup`, `/tags`, `/today`, `/todo`, `/triage`, `/undo` (no `/current` since job 216) with `CommandMatcher` (in Core; ties
in Levenshtein score are ordered by `SwapDistance`, which counts an adjacent swap as one edit, so `/opne` runs `/open`).
`QuickSwitcher` (default Ctrl/Cmd+P, see docs/key-bindings.md; job 364; `div.dialog.switcher` like the palette, opened by
`Main.OpenSwitcher` under
the palette's guards and never with the palette, which in turn doesn't open over it) lists `NoteSwitcher.Match`
(Core, pure: the trimmed query's non-whitespace characters in order, `OrdinalIgnoreCase` per char; recent, then
pinned, then the rest with a one-run match first, then by name; at most `MaxRows` 50) over `Snapshot.Notes` plus
`Snapshot.Sensitive` (a sensitive row shows `locked`); Enter or a click opens through `RequestOpen`, a query that
matches nothing offers `Create "<query>"` (`Actions.CreateNote`, as `/new`), Esc or a backdrop click closes and
focus returns to `.layout` (`tabindex="-1"`). Opened by `Split view` (job 1156), it also lists pages
(`NoteSwitcher.MatchWithPages`): after recent and pinned, before the other notes, by the same match, marked `page`; the
50 rows count only notes, and `Create` needs a query that matches no page either (docs/split-view.md). After a pick
(job 803) the picked note's editor has the focus, also when it is the note already open (`NoteEditor.FocusAsync`,
nothing reloads); a pick that asks to discard first leaves the focus to that dialog. The bundle swallows
`Mod-p`/`Ctrl-p` and `index.js` prevents the default of Ctrl/Cmd+P (no Alt/Shift) on `globalThis`, so the web view
never prints.
`/todo every <weekday|day|month> <text>` (job 168) adds a recurring todo (`TryParseRepeat`, then `AddTodo`), accent
`Added: <text>`; a missing or bad unit or missing text is red `Type /todo every <weekday|day|month> <text>.`; a bad
date stays red `Type /todo <yyyy-MM-dd|today|tomorrow> <text>.`. `/done <text>` picks among `Snapshot.Todos` with
`TodoPicker.Pick` (blank: red `Type /done <text>.`; unreadable list: `TodosUnreadableText`; then the CLI's red
texts) and marks that todo done at once, with the same status and Undo as a tick (job 1077). `/undo` (argument
ignored) runs the open Undo offer (docs/desktop.md), or shows red `Nothing to undo.`.
`/new <title> [--template <name>]` (job 165): the first whitespace-separated `--template` token (ignoring case)
splits the trimmed title from the trimmed template name and calls `DesktopActions.CreateNoteFromTemplate(title,
template)` (`NoteTemplates.Prepare` with the injected local clock, then `CreateWithText`; the Templates texts, no
key-store call); Done opens the note through `RequestOpen` with accent `Created <name>`, else the red text; a blank
title or template is red `Type /new <title> --template <template>.`; without the token `/new` is unchanged.
`/today` (argument ignored; the top bar's `Today` button runs the same `Main.ShowToday`, job 216) asks `Discard changes to <name>?` first when another note has unsaved changes (not
when the open note is today's note itself: the editor stays as it is, unsaved text included), then
calls `DesktopActions.OpenDailyNote()` and opens the note (a sensitive one through the unlock flow), with the
accent `Created <name>` after a create and the red failure text otherwise. With today's note already open it keeps
the editor and only closes a shown page (Triage, People, Tags, Settings, Appointment).
`/meeting [<number>|<H:mm>|<title>]` (jobs 167, 381) picks the appointment from the shown `Snapshot.Current`
through `DesktopActions.SelectMeeting` (`MeetingNote.Select`, the CLI's rules and texts; numbered as `context
current` numbers them, the desktop no longer shows the numbers, job 216) and works like `/today` through
`DesktopActions.OpenMeetingNote(appointment)`; an all-digits argument that is no valid number is red
`Type /meeting [<number>|<H:mm>|<title>].`, the CLI's texts in red otherwise, a failed write red `Can't write
<name>.`. Opening or creating a meeting note never asks anything more (job 632).
`/briefing` (job 172, hint `Open today's briefing`, argument ignored) works like `/today` through
`DesktopActions.OpenBriefing()` (`BriefingName()` for the unsaved-changes check): accent `Created <name>` after a
create, red `briefings is sensitive, so no briefing can be written.` (`BriefingSensitiveText`) or
`Can't write <name>.` (`BriefingFailedText`).

## Focus mode

Job 806: focus mode while split keeps both panes (the strip and both sidebars hide as usual, and
`.layout.focus.split > .current-region` is not capped at 72ch); see [split-view.md](split-view.md).

Job 659 (story #478): `/focus` (hint `Hide everything but the editor, or show it again`), the focus key (default
Ctrl/Cmd+Shift+F, see docs/key-bindings.md) on `.layout` (`f` or `F`, no Alt; never while the palette, the quick
switcher or a confirm/share dialog is open) and the
More actions item `Focus mode` (`button.focus`, `menuitemcheckbox` right after `Pinned`, plain and sensitive notes,
checked while on) toggle `Main.focusMode`. It is for the session only: nothing is written (not `settings.json`), and
a restart starts without it. While it is on (`Focused`: a note open and no page) `.layout` gets `focus`, the icon
strip and both `aside` regions get `hidden`, the separators are not rendered, and the search-back button,
breadcrumb, `MeetingTodosPanel`, subpages, `SourcesPanel` (so the source key, default Ctrl/Cmd+Shift+O, does nothing), `HistoryPanel`,
`PersonPanel`, `ItemPanel` and `LinksPanel` are not rendered; the top bar, the editor with its format bar, the
rename/subpage/move field, `role=alert` lines and the decision-clash lines stay. `app.css` zeroes every column but the current region's and centres it at
`72ch` + its padding; `[hidden]` rules for the strip, the sidebars and the status bar let the markup hide them.
`StatusBarView` gets `Focus` and hides its footer unless a recovery warning is open, the message is red (its class, or a
line's), or an Undo offer or an undo's result is open (job 1077). The sidebar layout is never changed, so off again
shows the same widths and collapsed states.
Esc in the note editor ends it (`NoteEditor.OnEscape`, raised by an Escape keydown on `.note-editor`); the bundle
stops an Escape it uses itself (see [desktop-editor.md](desktop-editor.md)), and the palette, switcher, dialogs, the
top bar's popovers and the rename/subpage/move fields handle their own Escape outside the editor, so it stays on.
More actions sits in the editor's bar (job 1130), so `NoteEditor` skips an Escape from its pill or menu and focus mode
stays on there too. With no note or on a page `/focus` (and the key or item) shows red
`Open a note to use focus mode.` (`Main.FocusNeedsNoteText`). Opening a page or closing the note ends it (checked
after each render, so closing that page doesn't bring it back); opening another note keeps it.

## Moving todos

**Moving todos** (job 599; marker rules in [storage.md](storage.md)): in `DesktopActions.SaveNoteNow`, after the
decision numbering, a plain note's `Saved` result (never a restore, a sensitive note, an `Unchanged` or refused save)
runs `MoveTodos`: for each `TodoMove.Find` line (at most 20; the rest wait for the next save that changes the text)
the target is written first through `ReadForEdit` + `SaveIfUnchanged` with the history (line endings and BOM kept,
one version), then `NumberWritten`; then the note is saved once more without the moved lines (no new version). Since
job 685 the target gets `Moved` and then each line of the todo's block (`TodoMoveLine.Children`, outdented, in the
target's line endings), and the source loses the todo and its block (`Without` with `Indexes`); a block over
`TodoMove.MaxChildLines` (200) is refused in red with `Too many lines under this todo. The todo stays.` before
anything is written, and the save's other moves still run. A line leaves only after its target was written, so a
todo is never lost; if that last save fails the targets hold the
todo and the note still does (`Can't write <name>. The todo stays.` first). Targets: a page (`FindPage`; a sensitive
one is refused), or for `@next`/`<name>@next` the next instance (`TodoMove.Next`; `@next` from the day after the
occurrence note's date, `<name>@next` from today, the actions' clock, or from the day after the source's date when
the source is an occurrence of that meeting); the calendar feed is fetched at most once per save, only for a meeting
move (`Lazy` over `CurrentView.Fetch`). An instance without a note gets it **early** through `MeetingNote.Ensure`
with the appointment, its attendees' topics (`TopicsFor`, as `OpenMeetingNoteNow`) and `keepCarried:
TodoMove.CarryFilter(...)`, so a later `/meeting` finds it (`Unchanged`); a sensitive legacy note is refused. Texts
(`TodoMove`): accent `Moved to <name>.` or `Moved <n> todos.`; red `No page <T>. The todo stays.`,
`This todo is already in <name>. The todo stays.`, `Can't move todos into <name>.`,
`Can't write <name>. The todo stays.`, `No next <part> meeting. The todo stays.`,
`[=>@next] works only in a meeting note. The todo stays.`, `No meeting <name>. The todo stays.` (no `Meetings/<name>`
page and no instance); moves and a refusal show `<moved text> <first refusal>` in red. `ActionResult.TodoMoves`
carries the `TodoMoveEdits(Text, Moved, Targets, Refusals)`. `NoteEditor` shows `TodoMove.StatusText` (OneLine,
before a decision notice) in place of `Saved.`; when lines moved it calls `ContextEditor.applyTodoMoves(element,
movesJson, saved)` (`{"lines":[[index, line, [child...]]...]}`, `TodoMovesJson`, job 685) instead of `markCleanIf`:
one transaction out of the undo history removes each line equal to a moved one nearest its index (`todomove.js`
`applyTodoMovesText`) and the lines right after it while they equal the row's children in order (leading spaces and
tabs and a trailing `\r` ignored, blank matches blank); from the first child that differs (typed during the save) the
rest stay, so no text is lost. `readMoves` accepts only 3-element rows `[int >= 0, string, string[]]` with at most
200 children, and at most 20 rows (else `null`). Then the page is clean only if its text equals the saved text; text typed during the save keeps it dirty and restarts the
pause. A moved line that was edited during the save is not found, so it stays on the page and a later save may move it
again: a duplicate in the target, never a lost todo.

**Move picker** (job 599, `todomove.js`, `view.js` `todoMovePicker`): typing `[=>` in the first paragraph of an open
local task item (`list_item` `checked === false`, `kind === "local"`; never in a code span or code block, `moveRange`)
opens `ul.todo-move-picker` (`role="listbox"`, `aria-label` `Move to`, `li` `role="option"`, `aria-selected`, rows by
`textContent`). The query is the text after `[=>` up to the cursor (spaces allowed, no `[`/`]`, at most 200 chars;
`moveQuery`); the picker asks `EditorInterop.MoveTargets(query)` (`[JSInvokable]`, `"[]"` without a source or for a
query over 200 chars; `MoveTargetsJson` keeps one-line names of at most 200 chars) which `NoteEditor` serves from
`DesktopState.MoveTargets(source, query)` (none for a sensitive note): `@next` first in an occurrence note, then
`<part>@next` per meeting page `Meetings/<part>`, then the other note names (not the source, not occurrence notes;
sensitive notes are never listed), each containing the trimmed query ignoring case, at most `MaxMoveTargets` (20),
`List()` only. `moveRows` keeps that order (no match: unselectable `No matching pages.`); `moveKey`: arrows move,
Enter/Tab put `<name>] ` over the query in one undo step (`closeHistory`), Esc closes until the cursor leaves the
marker, any other key (space too) types; blur or leaving the marker closes it. Styles: `.todo-move-picker` shares
`.decision-picker`'s rules in `app.css` (theme variables, `:focus-visible` ring). Test hooks: `moveQueryJson`,
`moveRowsJson`, `moveKeyJson`, `moveAttrsJson`, `applyTodoMovesText`, `todoMoveJson(markdown, at, targets, key)`.

## Meeting note

**Meeting note:** `MeetingNote` (Core) names the note `Meetings/<title part>/yyyy-MM-dd` (job 220; local start
date, invariant). `TitlePartFor`: the one-line title with `/ \ : * ? " < > |`, control and (job 897) invisible
characters as spaces, collapsed, trimmed, cut to `MaxTitlePart` (100) without splitting a surrogate pair, trailing
`.md`, dots and spaces stripped, then leading dots and spaces; a part `ValidateTitle` still refuses (a Windows-reserved stem) becomes
`Meeting <part>` (cut and trimmed again), an empty one `Meeting`; always valid and equal to `NormalizeTitle`.
`LegacyNameFor` keeps the old top-level `yyyy-MM-dd <title>` rule (89-character cut, leading dots kept);
`IsNoteOf(appointment, name)` is true for either name, ignoring case (the desktop's unsaved-changes checks for
`/meeting` and `Create a new note`).
**Shown title** (job 1065): `MeetingNote.ShownTitle(name)` (raw text) is the one rule for every place that shows a
note's title alone: `<title> yyyy-MM-dd` for a name `DayOf` accepts (exactly `Meetings/<title>/yyyy-MM-dd`,
`Meetings` in any case, a real date in ASCII digits), else the last segment. `NoteInfo.Title` stays the last segment,
and a meeting's own page lists its notes by date. `meetingTitle` in `markdown.js` is the same check.
`Format` writes `# <title part> yyyy-MM-dd` (the shown title), `#meeting`, `- Title:`, `- Time:`
(`MeetingNote.Time`), `- Location:` (only when set), `- Attendees:` (`@[name]` mentions, or `none`) and, since
job 381, empty `## Notes`, `## Decisions` and `## Actions` sections (`SectionsText`; todos under Actions are
ordinary note todos).
`Ensure(notes, appointment)` returns `Existing` for an existing new-style note (any case), else `Existing` or
`Sensitive` for a top-level legacy note, all without writing; else it creates the missing `Meetings`
(`# Meetings\n`) and `Meetings/<part>` (`# <part>\n`) through `Create`/`CreateChild` (existing ones in any case are
reused, their spelling kept) and the note through `CreateChild` with the shown title of its name as heading, so in the
page's spelling (a race counts as existing). An old note keeps its `# yyyy-MM-dd` heading until the user changes it
(**Old headings** below). A sensitive
top-level `Meetings` throws a plain `IOException` (the `Can't write <name>.` line). Existing legacy notes are
never moved. **Carry-over** (job 245, `MeetingCarryOver.cs`): only when `Ensure` creates the note, it appends
`MeetingCarryOver.Section` for the previous occurrence: `Previous(notes, meetingPage, date)` is the latest direct
subpage of the same `Meetings/<part>` page (any case) titled exactly `yyyy-MM-dd` (a real date) before the day;
`Extract(markdown)` gives, in line order, every open `NoteTodoParser` todo and checkbox (`Parse` plus
`ParseCheckboxes`, job 329; `Raw`, leading spaces/tabs removed), every `ParseCarried` line (job 330) as `- LATER ` (job 602)
and the text after its marker as written (also inside an Open points section, once)
and the lines of every ATX `Open points` section (ignoring case, outside fences, up to the next heading of the same
or higher level outside fences; copied as written without its heading, outer blank lines dropped; a todo in it once),
`\r` dropped. Since job 685 each copied todo (open todo, checkbox or `[>]` line outside an Open points section)
comes with its block (`NoteTodoParser.BlockLength`), outdented by the todo's indent: a `[>]` line inside it is
written as `<its outdented indent>- LATER <text>`, and a todo inside a copied block is not copied again on its own.
Lines inside an Open points section stay exactly as written. `ExtractGroups` gives the same lines grouped (a todo
with its block, every other line alone; `Extract` flattens them), and `CarryOver` applies `keepCarried` to each
group's first line, so a todo a save moves early (`CarryFilter`) leaves its block out too. The cap below counts
child lines. `Section(name, lines)` writes `\n## From last time\n\nFrom [[<name>]]:\n\n` (`NoteLinkText.Format`, so a
`[`, `]` or `\` is escaped, job 957; plain `From <name>:` for a name with `#` or a backtick) and at most `MaxLines` (200)
lines, then a blank line and the italic paragraph `_… and <k> more in the previous note._` (job 955). The previous note
is read through `BoundedFile` at `MaxPreviousBytes` (1 MiB), never written; too large, unreadable (`IOException`,
`UnauthorizedAccessException`) or nothing open: no section. The copied `- GLATER` lines stay open in the older occurrences, but the todo views show each such todo once: the latest
occurrence holding the text decides (job 578, carried copies in [storage.md](storage.md)). `Ensure`'s
`beforeReadPrevious` is the test hook. **Topics** (job 253): `Ensure(..., topics)` writes, only when it creates the
note and the list is non-empty, `TopicsSection(topics)` before the carry-over: `\n## Topics\n\n`, then
`- @[<Person>]: <OneLine text> (from [[<note>]])` per topic (`NoteLinkText.Format`, `[`, `]` and `\` escaped since
job 957; plain `(from <note>)` for a name with `#` or a backtick), at most `MeetingCarryOver.MaxLines` (200), then a
blank line and the italic paragraph `_… and <k> more._`; null or empty: today's bytes. `Today(calendar, feed, day)`
gives the numbered list (`CurrentView` order: files plus feed).

**Old headings** (job 1070, `MeetingHeadings.cs`): Settings > Meeting notes > `Check headings` changes them once;
nothing runs by itself. `Scan(notes)` only reads: the notes `DayOf` accepts whose first ATX heading outside fences is
exactly `# <their date>` (also below a BOM, blank or attribute lines), the number of notes with a link to one, and the
notes it couldn't read. `ChangeHeadings(notes, scanned, history)` takes only scanned names, reads every note again and
changes the heading to `# <shown title>` and the heading part of `[[<note>#<date>]]` and the note's own `[[#<date>]]`
(alias and `.md` kept; links in code, and links that jump to another heading equal to the date, stay). Every save goes
through `SaveIfUnchanged` with the history, and each changed line keeps its own line end. Order: links in other notes
first, then each heading with the note's links to itself. When a link can't follow (a failed save, a change on disk, or
a title that wouldn't read back, such as one with a backtick), its note is named and the linked note keeps its old
heading, so a later run finds it again. A note that isn't valid in its encoding is named and left alone; sealed notes
are never opened.

## Daily note

**Daily note:** `DailyNote` (Core) names the note `yyyy-MM-dd` (invariant) for the local day. `Ensure(notes, day,
compose)` returns `Existing` or `Sensitive` for a note of that name without calling `compose` or writing, else
creates the top-level note through `CreateWithText` (a `NoteExistsException` race counts as existing).
`Compose` writes `# <name>`, `## Appointments` (`CurrentView.Time` lines, `(no title)`, ` (<location>)`,
`- No appointments.`, unreadable calendar files and a failed feed as lines) and `## Todos` (open todos due on or
before the day, overdue ones with ` (due yyyy-MM-dd)`, `- Nothing due.` or `- Can't read todos.json.`); every
inserted text is one line; it shares `Fetch`, `FeedEvents` and `DueOn` with `CurrentView` and never opens
`context.db`. An existing daily note is never read, changed or replaced (except by the day's end below).
**Forms** (job 584, `DailyNoteForm`): `Format`/`Compose` write the bullet form, one bullet list with no blank lines:
`# <name>\n- ## Appointments\n  - <line>\n- ## Todos\n  - <line>\n` (each former `- <text>` line becomes `  - <text>`
under its heading bullet; `No appointments.`, `Nothing due.` and `Can't read todos.json.` too), and `Ensure` adds the
created name to `outline-notes.json` (see storage), so the desktop opens it as an outline note; an `Existing` or
`Sensitive` note is not added, and a failed flag write still returns `Created` (the note then opens as prose).
`AppendSections(text, …, form)` writes either form; the briefing passes `Prose`, so the old "same bytes as the daily
note" rule now holds per form. Notes written before job 584 stay prose and are never converted.
**Template** (job 1181, see storage.md): `EnsureText(notes, day, compose)` creates a missing note from
`ComposeFor(notes, todos, calendar, feed, day, localNow)`: the graph's daily template filled for that day (its exact
text, an outline note only when the template is one in `outline-notes.json`), or the standard note above with a
`DailyNoteResult.Problem`. The app shows the problem in red in the status bar once the note is open
(`ActionResult.TemplateProblem`; the start note through
`DesktopState.OfferStartProblem`); the texts are `Template <name> is for something Context doesn't know, so <day>
got the standard sections.`, `Templates <a> and <b> are for something Context doesn't know, …`, `Can't read
template <name>, …`, `Can't read templates <a> and <b>, …`, `Templates <a> and <b> are both for daily notes, …`
(`all` for three or more, listed `<a>, <b> and <c>`) and `templates is sensitive, so its templates can't be used and
<day> got the standard sections.` Adding, changing or removing a template never touches an existing daily note.

## Day's end

**Day's end** (job 171, Core `DayEnd.cs`; job 632 dropped the time tracking part): `DayEnd(notes, todos, calendar,
feed)` never writes a `## Worked` section; one that a note already has stays as it is.
`RefreshStandup(D, zone)` (job 265) replaces or adds D's `## Standup` section (`## Standup\n\n` + `Standup.Compose`)
(creating the daily note through `DailyNote.Ensure`; never for a sensitive D). It never throws: a last-resort catch
gives `WriteFailed` (D's name, not changed), for example when the calendar throws while a missing note is composed
(job 958). **Standup:**
`Standup.Compose(todos, calendar, feed, today, zone[, out todosUnreadable[, out calendarUnreadable]])` (Core, read
only) gives `Yesterday (<last
workday>)` (`Standup.LastWorkday`: the latest Monday to Friday before today; `- Done: <text>` for todos done (local
date in zone) from that day to yesterday, oldest first; else `- Nothing logged.`), `Today` (the daily
note's appointment lines via `DailyNote.AppendAppointmentLines` without `- No appointments.`, then the due
non-waiting todos as in `## Todos`; else `- Nothing planned.`) and `Blocked` (every open waiting-for todo, `- Person:
Rest (follow up yyyy-MM-dd)`, `- Person (follow up …)` when there is no rest; else `- Nothing blocked.`), blank lines
between blocks; a bad `todos.json` puts `- Can't read todos.json.` in place of each block's todo lines. The
appointment lines are built apart (job 958): when reading the calendar files or the feed throws anything (beyond the
`FormatException` that makes a file its own `- Can't read calendar/<file>.` line), they are dropped, the one line
`- Can't read the calendar.` (`Standup.CalendarUnreadableLine`) stands in their place, the due todos follow as usual
and `calendarUnreadable` is true; the exception is never read, so no message, type or path reaches the text.
`MoveTodos(D)` calls `TodoStore.MoveDue(D, D+1)` (open todos due on or before D get due D+1, id/created/repeat
kept, one write, none when nothing is due) and appends `- <text>` lines to `## Moved to tomorrow` in D's note and
`## Moved from <D>` in D+1's (created after the move; in a prose note the moved section still goes after an existing
`## Worked`); `CloseDay(D)` is exactly `MoveTodos(D)`, so nothing due writes nothing. Job 1181: a missing note is
created from the daily template (one lookup per close, DayEnd's injected `localNow` clock) and
`DayEndResult.TemplateProblem` names the day's note when both notes are created; the desktop shows that problem in red
in place of the success text, or after the text of a failure. Every edit is `ReadForEdit` +
`SaveIfUnchanged` with 3 retries; a sensitive D (or D+1 for the move) is never read or written.
**Forms** (job 584): `DayEnd.DailyForm(text)` is `Bullet` when the body after the `# ` title line is non-empty and
every non-blank line starts with `- ` or two spaces, else `Prose`, chosen per note. A prose note gets every section
above byte for byte as before. A bullet note keeps one bullet list (other bullets and their order kept; trailing
blank lines dropped before an append): `MoveTodos` adds `  - <text>` children to `- ## Moved to tomorrow` in D (a new
one at the note's end) and to `- ## Moved from <D>` in D+1 (a D+1 it creates is a new bullet-form
daily note); `RefreshStandup` writes `- ## Standup` with each block's label as `  - <label>` and its `- ` lines as
`    - <text>`, blank lines dropped (`Standup.Compose` itself is unchanged).
Nothing closes the day by itself and the day's end never reads or writes `settings.json`; an older `"dayEnd"`
property there is never read and is kept by every write. **Saved searches** (job 207) live in the same file: `"savedSearches":[{"name":"…","query":"…"}]`
in saved order (`SettingsStore.ReadSavedSearches`/`SaveSavedSearches`, `SavedSearch(Name, Query)`; rules in
`SavedSearches`: name trimmed with whitespace runs collapsed, 1 to `MaxNameLength` (50) chars, no control or
format characters (bidi marks, zero-width) or lone surrogates, unique ignoring case; query a valid tag filter of
at most 200 chars (work item numbers too, see Tag filters in tags.md) or a full-text text of 3 to 200; at most
`MaxCount` (50)). A non-array, an item that isn't an object with exactly string `name` and `query`, or a broken
rule throws `SettingsStoreException`; a saved-search write re-checks `savedSearches` and never overwrites a
broken file. Every write uses relaxed JSON escaping (non-ASCII as is) and throws
`SettingsTooLargeException` (an `IOException`), writing nothing, when the file would be over 64 KiB. `DesktopActions.SaveSearch(name,
query)` (texts `Type a name for the search.`, `A search name can be at most 50 characters, without control
characters.`, `Can't save that search.`, `A saved search named <name> already exists.`, `Can't save more than 50
searches.`, `settings.json would be over 64 KiB. Nothing was saved.`, Failed `Can't read settings.json. Nothing was saved.`, Done `Saved search <name>.`) and
`RemoveSavedSearch(name)` (ignoring case; a name that can't be normalized is gone; Refused/`Missing` `That saved search is gone. Nothing was done.`, Done
`Removed saved search <name>.`) are the only writers. End the day (`end-day`) is the first item of the More actions menu while today's daily note is open (job 216, plain
and sensitive alike; job 200 had it on the dashboard). `Main.RunPageAction("end-day")` saves unsaved editor text
first (a failed save is red `Save <name> first.` and nothing is written), calls
`DesktopActions.EndDay(Snapshot.Today)`, shows the result in the status bar (grey on Done/Unchanged, `Day closed.
Moved <n> todo(s) to <D+1>.`, else red) and then reloads the editor (`NoteEditor.ReloadAsync`) so the new
`## Moved to tomorrow` section shows and a later save is not refused as changed on disk; Standup
(`standup`, job 265) is the next item on today's note and works the same way through
`DesktopActions.WriteStandup(Snapshot.Today)` (grey `Standup written to <D>.`, also when the calendar line stands in
for the appointments, red `<D> is sensitive, so no standup can be written.` or `Can't write <name>.`); `/standup`
(hint `Write today's standup`, argument ignored) runs it on today's note. From another note or no note it opens
today's note first, like `/today` (another note's unsaved text saved first, or the discard dialog asks), and runs the
Standup item only when today's new editor raises `NoteEditor.OnLoaded` (once, when its first load after the mount
ended), so the section is written only through the item that saves, writes and reloads the editor (job 958); a
cancelled discard dialog, a failed open or another open in between writes nothing. `Program.cs` calls only `DesktopActions.AutoBriefing()`
at start and every `DayEndInterval` (30 s) from its `briefing` timer (Busy: Refused, skipped).

## Morning briefing

**Morning briefing** (job 172, Core `Briefing.cs`): the stored page `briefings/yyyy-MM-dd`, a subpage of the
top-level `briefings` note (`# briefings\n`, created when missing). `Compose(todos, calendar, feed,
today, reviews, outlook, outlookProblem)` writes `# yyyy-MM-dd`, the daily note's `## Appointments` and `## Todos` byte for byte
(`DailyNote.AppendSections`), `## Follow-ups` (job 243, see Waiting for), `## To review` (job 256, see Review dates); every inserted name is one line
through `SafeText.Clean`. `Ensure(notes, day, compose)`: a sensitive `briefings` is `Sensitive`
(nothing read or written), an existing page `Existing` without calling `compose`, else `CreateChild` (a race counts
as existing); an existing page or `briefings` note is never changed. `ShouldCreate(today, atStart)` (job 632):
only `atStart` on Monday to Friday, so a later tick never creates one.
`DesktopActions.AutoBriefing()` (the first call that runs is the start) creates the page once per day when
`ShouldCreate` holds and then offers it through `DesktopState.OfferBriefing(name)`; an existing page is only
remembered, never offered. `Main` takes the offer (`State.TakeBriefing()`, in `OnInitialized` and after every
state change) and opens the page when no note has unsaved changes, no dialog or edit field is open and the open note
is not the changelog note opened at this start (job 1062, see [changelog-notes.md](changelog-notes.md)); otherwise the
editor is left alone and the accent status reads `Today's briefing is ready: briefings/<day>. Type /briefing to open
it.`. The page is a snapshot, never refreshed.
**Outlook in the briefing** (job 605): `Compose` also takes `outlook` (appointments) and `outlookProblem` (a line or
`null`), passed to `DailyNote.AppendSections(..., extra, problem)`: the Outlook items join the feed's in
`CalendarStore.Day(today, [.. feed, .. extra])` order (as `DesktopState.DayAppointments` shows them) and the problem is
one more `- <text>` line after the feed's, both cleaned to one line. `DesktopActions.ComposeBriefing(day)` (run only
inside `Briefing.Ensure`'s `compose`, so only when the page is created) reads
`DesktopState.OutlookForBriefing(day)`, which is `OutlookDay(day)` (setting, cache, `OutlookTimeout`; can hold the
action queue up to 10 s once per day), and passes `OutlookStatusLine.Text(status)`: e.g. `- Outlook isn't running.
Start it to see its appointments.`, `- Can't read Outlook (timed out).`. Outlook off (no setting, `NotInstalled`,
`Unsupported`) asks nothing and writes the same page as before. So with Outlook on, its appointment titles,
locations and times are stored on disk in `briefings/<day>.md`. The daily note and the standup pass no Outlook data.
The Settings hint under the Outlook checkbox says so (job 932): `The morning briefing saves today's appointments in a
file in the briefings folder.`
