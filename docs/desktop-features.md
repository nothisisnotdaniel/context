# Desktop: editor extras, sidebar panels, Outlook, mail, mail files and update

Read this before you change review dates, the Last closed tasks panel, the attribute box, decisions or heading links in the editor, the sidebar appointments panel, meeting todos, Outlook and the Mail digest, smart paste, web links, note sources, mail files (.eml), screenshots, the command bar, the crash log or the update.

## Review dates

**Review dates (job 256, Core `ReviewDateParser.cs`, `NoteReviews.cs`):** the first line outside fences that is
optional spaces/tabs, optionally `-`/`*`/`+` and one space, `review:` (ASCII case ignored), optional spaces/tabs,
`yyyy-MM-dd` (ASCII digits, a real date) and only trailing spaces/tabs is the note's review date
(`ParsedReview(Line, Due, Raw)`; `SetDate(raw, day)` swaps only the date). `TagIndex.Reviews()` gives
`NoteReview(Note, Line, Due, Raw)` rows of notes with a stored time; `NoteReviews.Due(reviews, today)` keeps
`Due <= today`, ordered by due, note ignoring case, then ordinal. `NoteReviews.Reschedule(store, review, day,
history?)` and `Remove(store, review, history?)` (the line and its line end; a last line without one takes the line
end before it) work like `NoteTodos.Complete` (same `NoteTodoResult` and texts). `DesktopSnapshot.Reviews` (the due
rows) and `ReviewsUnreadable` are filled in `DesktopState.Build` under the index lock after `NoteTodos.Load`;
`DesktopActions.RescheduleReview(review, months)` (today from the local clock + `AddMonths`, 1-120) and
`RemoveReview(review, confirmation)`. `ToReviewPanel` (after `TodoPanel` in `aside.todos-region`, only with due
rows or unreadable: `section.to-review`, `h3 To review`, red `Can't read the review dates.`) has per
`li.review-item` `button.review-note` (opens), grey `since yyyy-MM-dd` when overdue, `button.review-3m`,
`button.review-1y` and `button.review-remove` (`ConfirmDialog` `Remove the review date from <name>?`); a
non-Done result is red in the status bar. `Main.ReviewHeld` refuses with `Save <name> first.` when the note is
open with unsaved changes (nothing saved); `Main.Reviewed` reloads the open, clean note. `Briefing.Compose` writes
`## To review` after `## Follow-ups`: `- [[<name>]]` per due note (`NoteLinkText.Format`: `Plan [draft]` is `[[Plan \[draft\]]]`, job 957) (` (due yyyy-MM-dd)` when overdue), else
`- Nothing to review.` or, with `null` reviews (`DesktopState.ReviewsForBriefing`), `- Can't read the review
dates.`. The CLI is unchanged.
`Briefing.Compose` writes `## Follow-ups` after `## Todos`: `- <Person>: <Rest>` per open stored one with
`Due <= today` (` (due yyyy-MM-dd)` when overdue), else `- No follow-ups due.` or `- Can't read todos.json.`.
Triage's `Delegate (W)` (after Todo; key w) form has Person (focused), Todo text (prefilled) and Follow-up date
(empty: today+7); `DesktopActions.TriageDelegate` adds `WaitingFor.Compose(person, text)` through `AddTodo` and
removes the line like `TriageToTodo`; a name `NormalizeTyped` refuses or that doesn't read back (a `]`) is red
`Type a person's name.` (`TriagePersonText`).
`TodoPanel` has an entry row (`DesktopActions.AddTodo`). `NotesPanel` has a new-note entry row (text field + `New
note`; Enter or the button calls `CreateNote`; on Done the field clears, the note opens through `Main`'s `RequestOpen`
(a dirty editor asks first) and a `role="status"` line shows `Created <name>` (accent), else the red text). While a
note is open its actions are in its header's More actions menu (also when the note can't be read; job 200), and
`.note-toolbar` above it exists only while a form is open: `Rename` swaps in a prefilled name
field (Enter or `Save name` renames and reopens the note under the new name; Esc or `Cancel` closes the form;
a dirty editor is refused with red `Save <name> first.`), `Delete` asks `Delete <name>? This can't be undone.`
(`ConfirmDialog`, confirm label `Delete`; on confirm the main region shows the `p.no-note` placeholder) and `Open in
default editor` calls `OpenExternally` (red text on failure; an empty note opens on every OS, job 939). Recently opened notes (job 240, replacing job 152's tree):
`NotesPanel` draws only the notes opened most recently, one flat `ul.note-list.recent-notes` (no toggles, no nested
lists): the entries of `State.Recent` that name an existing note (ordinal match against `Snapshot.Notes` or
`Snapshot.Sensitive`), newest first, at most `RecentNotes.MaxCount` (10). Each `li.note` holds a `button.name.cut`
with `DesktopText.NoteName(MeetingNote.ShownTitle(Name))`, for a subpage followed by a grey `span.note-parent` with the
parent's full name
(through `OneLine`; none for a person page, job 338); its `title` is the full name, the row of `OpenName` has `aria-current="page"`, and a sensitive
note keeps the visible `locked`. With notes but no listed entry it shows grey `No recently opened notes.`
(`p.recent-empty`); `No notes yet` and the red unreadable line stay. Core `RecentNotes.cs` holds the pure steps
(`Touch`, `Renamed`, `Removed`, `IsValidName`, `WithoutPeople`) and `RecentNotesStore`. **Person pages** (job 338,
`People.PersonOf`) never enter the list: `Touch` returns the list without that name, `Renamed` drops an entry that
becomes a person page, `RecordOpened` returns early for one (no change, no `Changed`, no write), and the list read
from `recent.json` goes through `WithoutPeople` in memory only (start-up writes nothing; the next normal write
rewrites the file). In search results (text and tag filter) a person page's button text is
`DesktopText.NoteName(<person>)`, the full name stays in its `title`. `RecentNotesStore`: `<root>/recent.json`,
`{"recent":[…]}` UTF-8 without BOM, relaxed escaping, temp file then move, never creating the root; read through
`BoundedFile` (64 KiB), anything broken, of another shape or with an invalid name reads as empty and the next write
replaces it. `DataWatcher` ignores the file; the CLI never names it. `DesktopState` loads the list once
(`Recent`, `ChangeRecent`). `Main.ShowNote` calls `Actions.RecordOpened(name)` whenever the open name becomes a
different non-null name (every route, also today's note at start), except the reopen after a rename or move of the
open note (`record: false`), since the action already applied `Renamed`. `RecordOpened` runs outside `Run` (never
Busy), never refreshes or throws, raises `Changed` and writes the file on `Task.Run` under its own lock (a failed
write is swallowed, the in-memory list stays); it is the one `Actions.` call `DesktopSourceTests` lets a non-handler
method make. `RenameNote`/`MoveNote` apply `Renamed` and `DeleteNote` (and `MergeNotes`) `Removed` when Done:
#366, under the same lock the new list is written first and swapped into `State.Recent` only when that write
succeeded (a `RecordOpened` touch made in between is kept, the step runs again on the touched list); a failed write
leaves `State.Recent` as it was, is swallowed and shows nothing. In tests,
`NoteOpener.OpenAsync` opens a note through `/open`, and `DesktopFixture.WriteRecent` seeds the file before the
state is built. A test that snapshots the data folder after an open first calls `DesktopFixture.WaitForRecentWrites()`,
a bounded poll until the internal `DesktopActions.PendingRecentWrites` (writes `RecordOpened` started, counted with
`Interlocked`, uncounted in the task's `finally`) is 0; `DesktopFixture.HoldRecentWrites()` holds the write gate on a
thread of its own (job 246). `FileSnapshot.Take` also leaves out the temp files of every ignored file
(`.<name>.<anything>.tmp` in that file's own folder, checked on the path before any read), so a snapshot that
ignores `recent.json` never sees or reads a write in flight; a test that proves no temp file is left lists the
folder itself (job 267). Pinned notes (job 278): the note menu's `pin` item (`menuitemcheckbox` `Pinned`, after
`History`, `aria-checked` from `State.Pinned`; only with a note open, plain or sensitive) calls
`Actions.SetPinned(name, pinned)` (`Run`, `refresh: false`): an already matching state is Done/Unchanged, a 21st pin
Refused with red `You can pin at most 20 notes.`, a failed write Failed with red `Can't write pinned.json.` (the file
is written first, `DesktopState.ChangePinned` only after, so the in-memory list stays). `NotesPanel` draws
`ul.note-list.pinned-notes` (`aria-label="Pinned notes"`, pinned order, existing notes only) above the recent list
with the same rows plus an inline svg `span.pin-icon` (`role="img"`, `aria-label`/`<title>` `Pinned`,
`currentColor`) after the name (the pinned rows come from `PinnedRows.Select`, shared with the icon strip; while the
left sidebar is collapsed the strip shows one `button.strip-pin` per row instead, job 608, see
[desktop-pages.md](desktop-pages.md)); the recent list leaves pinned notes out (all pinned: grey `No recently opened
notes.`). Job 696: each pinned and recent row's name button starts with a grey decorative `svg.row-icon` (a page, or a
lock for a sensitive note; see [desktop-pages.md](desktop-pages.md)), and the Pinned section can be folded. Core
`PinnedNotes.cs` holds the pure steps (`Pin`, `Unpin`, `Renamed`, `Removed`, at most 20) and
`PinnedNotesStore` (`<root>/pinned.json`, `{"pinned":[…]}`), sharing `NameListFile` (in `RecentNotes.cs`) with
`RecentNotesStore`, so it has the same read and write rules. Rename/move apply `Renamed`, delete/merge `Removed`,
writing the file only when the list changes (so tests that never pin never see it). The file is written first and
the in-memory list changes whether or not the write succeeded, so the pin follows the note (#366): when the write
failed, the action stays Done with its usual Kind, Reason, Text and Name and sets `ActionResult.PinnedNotSaved`, and
the status line (Main for rename, move and delete, `PersonPanel` for its rename or merge, `SimilarPanel` for merge)
turns red and ends with ` Pinned list not saved.` (`DesktopActions.PinnedNotSavedText`, added by
`Main.PinnedNotSavedSuffix` after the shown text). `DataWatcher` ignores it; the
CLI never names it. `DesktopFixture.WritePinned` seeds the file before the state is built. Order (job 451):
`PinnedNotes.Move(list, name, target)` puts `name` at the index `target` had (down lands after, up before; same
list for equal or unlisted names; entries naming no note keep their relative places); `Actions.MovePinned(name,
target)` (`Run`, `refresh: false`, under `pinnedWriteGate`, file first) is Done, Done/Unchanged with nothing written,
or Failed/WriteFailed `Can't write pinned.json.`. Each pinned `li` is `draggable="true"` (`dragstart` remembers the
rendered name, `dragend` forgets it, `drop` on another pinned row moves; nothing is read from `DataTransfer`;
job 664 (cursor changed by job 673): a pinned row and its name show the normal pointer on hover and `cursor: grabbing`
while pressed (`:active`) and while the `ul` is `dragging`; the `ul` has class `dragging` while a pinned note is
dragged (its rows' children then take no pointer events), and the row it is dragged over gets `drop-before` (the
note moves up) or `drop-after` (down), an inset `--accent-strong` line; the mark clears on `dragstart`, `dragend`,
`drop` and `dragleave` of that row, and the dragged row itself or a drag from outside marks nothing);
Alt+ArrowUp/Down on a pinned `button.name` (`aria-keyshortcuts="Alt+ArrowUp Alt+ArrowDown"`) moves it past the
visible pinned row above/below. A failed move shows red in the status bar until
the next Done move. Web view (job 673): the OS drag session, driven by the drag effect, normally draws its own cursor
during a native HTML drag, so the closed hand is only certain between press and drag start; the CSS keeps `grabbing`
for the whole drag as the closest match and forces nothing through JS. Recent rows are not draggable. A whole-folder
snapshot that includes `context.db` while panels may still load goes
through `DesktopFixture.SnapshotUnderIndexGate(syncFirst)` (under `IndexGate`; `syncFirst: true` for "before"), since
reading the file during a panel's index sync fails on macOS. An open subpage shows `<nav class="breadcrumb" aria-label="Breadcrumb">`
as the first child of `.note-area`: each ancestor a `button.crumb` opening it through `RequestOpen`, the last item a span with
`aria-current="page"`.
Below `NoteEditor`, before `HistoryPanel`, `PersonPanel` and `LinksPanel`, a note with subpages shows `<nav
class="subpages" aria-label="Subpages">` (`h2` `Subpages`; job 238): one `button.subpage-link cut` per direct child
from `Snapshot.Notes` (no disk read; `Title` ignoring case, then ordinal), text `DesktopText.NoteName(Title)`,
`title` the full name through `OneLine`, opening it through `RequestOpen`, and a grey `span.subpage-count`
(`1 subpage`/`<n> subpages`) for a child with children of its own; no children, no `nav`. A person page
(`People.PersonOf`, job 338) is a flat page: no `nav.subpages` even with children, and its More actions leave out
`New subpage` and `Move` (menu only; the actions themselves don't refuse). `people` and deeper pages keep both.
Below it the editor's `h2.note-title` shows only the page's own name (`MeetingNote.ShownTitle`: the last segment, for a
meeting note its title and date) and its `title` attribute holds the full name (job 235); the unreadable and
editor-failed lines and the status lines keep the full name. Both go through `DesktopText.NoteName` (`OneLine`, then
every bidi control U+202A-202E/U+2066-2069 becomes `�`); since job 897 `OneLine` already shows every invisible character
as `�`, and an attribute value field shows its value through `NoteName` too.
The title is 24px and bold (job 697); a daily or meeting note shows its day under the bar as `p.page-subtitle` (see
**Pages** in [desktop-pages.md](desktop-pages.md)).
The plain-note menu also has `New subpage` (field `Subpage title`, `Create subpage` /
`Cancel`, Enter/Esc; Done opens the page and shows `Created <full name>`) and `Move` (field `New parent`, prefilled
with the parent, empty = top level, `Move here` / `Cancel`; Done reopens the note and shows `Moved to <name>`);
both, like Rename, refuse a dirty editor with `Save <name> first.`. When either field closes (Cancel, Esc, a Done
Create subpage, a Done Move, also Unchanged), the focus goes back to the More actions button
(`button.page-menu-open`, `NoteEditor.FocusMenuButton()`, focused once it is enabled again; job 617); a refused or
failed action keeps the field and its focus. When the store's re-check finds the note or a folder on the way changed
(`NoteChangedException`), Move, Rename, Delete and Create subpage fail with the red line `NoteChangedText`:
`<name> changed on disk while Context was changing it. Check it and try again.` Rename prefills `Title`, Export suggests
`<shown title>.md` (`MeetingNote.ShownTitle`), and Delete of a note with subpages asks
`Delete <name> and its <n> subpages? This can't be undone.` (`1 subpage` for one). The palette's `/new <title>` does
what the entry row does (`/new` alone: red `Type /new <title>.`). The page editor is `wwwroot/editor/editor.js`
(`globalThis.ContextEditor`), built from `editor/src/` (`schema.js`, `markdown.js` with markdown-it `html: false`,
`view.js`, `index.js`, `mermaid.js`, `paste.js`); the JS `isLossless` stays for the bundle tests, but the desktop never calls it (job 210: no
reformat line, no `.lossy`, no `EditorInterop.IsLosslessAsync`).
Job 263 (Mermaid): `code_block` keeps its opening fence in the `fence` attr, so ```` ``` ````, `~~~` and longer fences
round-trip for every code block (the serializer keeps the fence character and makes it longer than any run of it in
the text). A fence whose first info word is `mermaid` (any ASCII case, `isMermaidFence`) gets the node view in
`mermaid.js`: the code (contentDOM), a grey hint (`Drawing diagram…`, `Can't draw this diagram.`) and the diagram as
an `<img alt="Diagram">` from a base64 `data:image/svg+xml` URL (job 912, `svgDataUrl`: the base64 of the SVG's
UTF-8 bytes, in plain JS; opened on its own, a data: document has an opaque origin, so nothing to revoke); the code is hidden while drawn unless the
selection is in the block (`mermaid-editing` decoration), and a click on the diagram moves the cursor there. Mermaid
runs only in one lazily made hidden iframe per page, `wwwroot/mermaid/frame.html` (hand-written; its own CSP
`default-src 'none'; script-src 'self'; style-src 'unsafe-inline'; img-src data:; base-uri 'none'; form-action
'none'`; one script `mermaid-frame.js`), with `sandbox="allow-scripts"` only: never `allow-same-origin`, never loosen
its `script-src`. On Windows the app starts WebView2 with `--disable-features=IsolateSandboxedIframes` (job 840,
`WebViewArguments`, Windows-only branch in `Program.cs`), so the sandboxed frame stays in the page's process and the
app itself serves `mermaid-frame.js` from `wwwroot`; macOS passes no browser arguments. Messages are checked by
`event.source` both ways and posted with target `"*"` (the frame's origin is opaque); the page takes only
`mermaidResult`-checked SVG strings (`<svg`, at most 5,000,000 chars) and sends only text that passes `shouldRender`
(not blank, at most 50,000 chars), one request per block at a time. Mermaid is initialised with
`securityLevel: "strict"` and no HTML labels; its error text never leaves the frame. The frame element's off-screen
rule `.mermaid-frame` is in `app.css` (`editor.css` styles only `.note-editor-body`).
Share HTML, export and the CLI show Mermaid fences as code.
Job 202: `NoteEditor` passes `Name` to `mount` (5th argument); `splitTitle(markdown, name)` keeps a
first line `# <name>` (ignoring case and surrounding spaces, or the name's last segment or, for a meeting note, its
shown title) and the blank lines after it as a hidden head that is never parsed and that `getMarkdown`/`roundTrip` put
back byte for byte, and inside the
editor a level-1 heading keeps `level` 1 (saved as `# `) but is drawn as `h2.heading-level-1` (`headingDom`; job 215: `editor.css` sizes it 2em, `h2` 1.6em, `h3` 1.3em, h4–h6 keep the browser defaults), while typing `# ` makes level 2 (`typedBlock` tests the input rules without a view).
Job 353: the desktop `RenameNote` rewrites such a title line (`NoteTitleLine.Rewrite`, the same rule) to the new
name, so it stays hidden after a rename; `NoteStore.Rename` (CLI) still leaves the bytes unchanged.

## Last closed tasks

**Last closed tasks** (job 683): `LastClosedPanel` sits in `aside.todos-region > .sidebar-panels` right after
`TodoPanel` and before `ToReviewPanel`. It loads `DesktopState.LastClosed()` (behind `Task.Run`, again on every
state change; only the newest load is kept) and renders nothing when the done log is missing or has no entries.
Otherwise it shows `section.last-closed` (`aria-label` and `h3` `Last closed tasks`) with up to
`LastClosed.MaxCount` (5) rows `li.closed-task > button.closed-open` (type `button`, text through
`DesktopText.OneLine`), each with a grey `span.closed-where`: the note's name, or `Done log`; the `title` is
`<text> — <that label>`, so a cut-off row still says where it opens. An unreadable done log shows red `Can't read
the done log.`. `LastClosed.Build` (Core, pure) takes the newest done-log entries in
`DoneLogView` order and pairs each with the newest unused `ClosedNoteSource` whose log line is the same and whose
note still exists (exact name); such a row opens that note at the todo's line, any other the done log at the
entry's line. `DesktopActions.CompleteNoteTodo` records the source (`DesktopState.RecordClosedNote`, in memory,
newest 20 kept) only when its done-log line was written; an undo
forgets it again (`ForgetClosedNote`, job 1077). A click calls `Main.OpenClosedTask` ->
`RequestOpen(note, line: n)`: the open note jumps in place (`NoteEditor.JumpToLineAsync`), else the note opens and
its `Line` parameter jumps once after mount; a dirty editor asks first and the line is kept only when the user
discards (Keep editing drops it). The jump is the editor's `scrollToLine` (see `desktop-editor.md`).

## Attribute box

**Attribute box** (job 236): `attributeSplit(body)` (internal; test hook `attributeSplitJson`) cuts the body after the
head into `attrs` (the run of attribute-shaped lines from the first body line on: a column-0 key per `KeyEnd`, at most
50 chars, directly followed by `::`, any value; plus the blank lines right after) and the rest; `mount` keeps `attrs`/
`cleanAttrs` raw and parses only the rest, `getMarkdown`/`markCleanIf`/`roundTrip` use `joinTitle(head, attrs +
serialize(doc))`, `isDirty` is also true when `attrs !== cleanAttrs`. `attributeRows(markdown, name)` and
`attributes(element)` give `[{key,value}]` (key as written, value trimmed); `editAttributes(attrs, editsJson)` (pure;
`[{line,key,value}]`, `line` -1 for a new row; unchanged rows keep their bytes, changed/new ones `key:: value` with the
block's line ending, control characters as spaces, malformed edits give `null`) and `setAttributes(element, json)`.
.NET reads rows with `NoteAttribute.Parse` (all or nothing, at most 1000) and `NoteEditor` shows `details.note-attributes`
(never `open`) right after `div.editor-bar` (after `p.page-subtitle` when there is one, job 697), re-read after
every mount, `ReloadAsync` and `ShowSavedAsync`; edits (value `@onchange`, Remove, Add with
`AttributeParser.NormalizeKey`, values `CollapseWhitespace`d) re-read the rows, set the dot from `isDirty` and restart
the pause. A value edit whose result equals the shown value (`DesktopText.NoteName` of the raw value, after
`CollapseWhitespace` and the cap) keeps the row's raw value, and an edit that leaves every row unchanged sends nothing
(job 952).
**Add attribute** (job 656): a mounted, unlocked note with no rows (once the mount's loads are in) shows
`div.attribute-first` in the box's place: a text-link `button.attribute-first-button` (`aria-expanded`;
`--accent-strong` for contrast on light themes, the global `button:focus-visible` ring) that opens the box's add row
(`input.attribute-new-key`/`-value`, `Add`, plus `button.attribute-first-cancel`) and focuses the name field. Cancel or
`Escape` in a field closes the row, clears it and focuses the button; a mount, `ReloadAsync` or `ShowSavedAsync` closes
it too. A successful add shows the box and focuses its `summary`; removing the last row focuses the button. A new block
(`attrs` was empty) is `key:: value\n\n`: LF, plus one blank line so the body stays its own paragraph; existing blocks
keep their bytes and line ending.
**Enter in the add row** (job 1174), in the box and under the button alike: in the name field it moves the focus to the
value field without checking the name; in the value field it adds as `Add` does. After an add in the box the focus is in
the empty name field (a click on `Add` there moves no focus). `NoteEditor` acts on `@onkeypress`, and only when the key
down before it was a fresh Enter (`AddRowKeyDown`: not `Repeat`, not `IsComposing`, no Ctrl, Cmd or Alt): the Enter that
confirms a character suggestion has no key press. While an add by Enter or a focus move still runs, another Enter does
nothing (`TakeEnter`).
A note that was read (or unlocked) but whose page editor didn't start (`mount` threw) shows red
`The editor couldn't start. <name> was not changed.` (`p.editor-failed`, never together with `.unreadable`) and
can't be saved; while the line shows, the editor host (`div.editor-host`) stays in the DOM but carries the `hidden`
attribute (job 938), so no half-built editor is left to type into. A failed `focus` after a mount shows nothing.

## Decisions in the editor

**Decisions in the editor** (jobs 343, 349, and 1110 for `?d` questions; `editor/src/decisions.js`, DOM-free, mirrors
`DecisionParser` char for char, checked by Jint parity tables: `decisionsJson` (each decision with its token and marker
end), `decisionReferences` (JSON `["5","ab12-9"]`, distinct, at most 500), `parseReference`, `applyDecisionEditsText`
(`{"set":[[index,old,new]], "decide":[[index,token]],"folder":guid|null}`: each set replaces that marker's token, each
decide turns that `?d` back into `!d` (job 1110), then `withFolderLine`), the picker (`pickerQuery(text,
pos)`, `pickerRows(decisions, query)` at most 20 `Decision <label>  <headline>` rows, an open question marked `open`,
else the one unselectable `No matching decisions.`, `pickerKey(state, key)`, `pickerAttrs()`) and
`copyButtonAttrs(label, ref, open)`). In `view.js`: after a `Done` save whose `ActionResult.Decisions` changed, `NoteEditor`
calls `applyDecisionEdits(element, editsJson, saved)`: the edits replace only the changed range in one transaction with
`addToHistory` false and no `OnChanged`, then `markCleanIf(saved)`; true when clean, else it stays dirty and the pause
restarts. Paste changes no marker (job 349: copies keep their token; the strip-on-paste of job 343 is gone). **Picker**:
typing `#!d` opens `ul.decision-picker` (`role="listbox"`, `aria-label` `Decisions`, `li` `role="option"`) at the cursor
with rows from `EditorInterop.DecisionPicks(query)` (`[JSInvokable]`) -> `DesktopState.DecisionPicks` (numbered
decisions of the log whose headline contains the query or whose label starts with it, own ones labelled by the number;
plain JSON strings, never a sensitive note's, at most `MaxDecisionPicks` 20); arrows move, Enter/Tab insert `#!d<ref> `
in one transaction (one undo step), Esc, space, a click outside or leaving the `#!d` text close it. **Copy reference**:
each numbered marker gets a `button.decision-copy` widget at its marker end (`setDecisionPrefixes(element, {own,
aliases})`, from `DesktopState.DecisionPrefixes(text)`, which only reads `decision-folder.json` and the stored aliases;
`aliases` is a list of `[prefix, alias]`, one per clashing prefix, job 1110); a click copies
`#!d<ref>` and calls `OnCopiedDecision(ref)`, and the note shows grey `Copied #!d<ref>.`. References are a decoration
plugin (no text change): `setDecisionTitles(element, [[ref, headline|null]…])` draws a known one as
`span.decision-ref` (role `link`, `title` the headline, through `OneLine` in .NET, `data-decision`) and an unknown one
as grey `span.decision-ref-unknown` (`title` `No decision #!d<ref>.`); code marks, code blocks and a paragraph's own
marker are skipped. `NoteEditor` reads `decisionReferencesIn` after mount, reload, restore and every `Done` save,
looks them up with `DesktopState.DecisionTitles(refs, sync: !Sensitive)` and sends the titles; a click on a
reference calls `OnDecision(ref, other)` -> `EditorInterop.DecisionClicked` (`other`: Cmd, or Ctrl outside macOS, was
held, so the note opens in the split view's other pane, [split-view.md](split-view.md)): in the open note
`scrollToDecision` jumps in place, else `DesktopState.DecisionNote(ref)` and `OnOpenDecision` -> `Main.RequestOpen(name, null, ref)`; no owner:
grey `No decision #!d<ref>.`. `scrollToDecision(element, token)` puts the cursor at the start of the decision
paragraph with that token, scrolls it into view and adds the node decoration `decision-flash` (none with reduced
motion); false when there is none, and the note shows grey `<name> has no decision #!d<ref>.`. The `Decision`
parameter jumps once after mount, like `Heading`. The picker, the copy buttons and `p.decision-clash` take every
colour from the theme variables and have `:focus-visible` rings.

**Open questions** (job 1110): a save that turned a decided `?d` back into `!d` says `Saved. ab12-42 is already decided,
so it is !d again. Decisions can't be reopened; ask a new question instead.` in the status bar, also when only the
marker had changed and nothing was written. The page where a question is decided is `DecisionPanel`
([desktop-pages.md](desktop-pages.md)). Pros and cons: a list that starts a bullet (`- + x`, `- - x`) has the attribute
`side` (`pro` or `con`) in `schema.js`, which keeps the `+` when the note is written. A `+` list anywhere else is still
written with `-`. The ones below an option of a `?d` or `!d` paragraph (`optionPoints` in `view.js`, the places
`DecisionOptions` reads) get the class `option-point` and show a plus or minus sign in place of the bullets; any other
`- - x` looks like a plain nested list. Enter in such a pro or con (`pointEnter`) starts the next one on the same side
as a bullet of its own (`- + x` below `- + x`), never a deeper item that the Decisions page would not read; Enter in an
empty one makes it a plain empty bullet, where `+ x` or `- x` can be typed.

## Heading links and the outline

**Heading links and the outline** (job 205): `outline(markdown, name)` (no DOM) and `headings(element)` (the live
document) return JSON `[{level,text}]` of the body's headings in document order (the hidden title left out; text is
the text nodes plus each chip's raw text, marks dropped, a line break as a space, trimmed); `scrollToHeading(element,
index)` puts the cursor at the start of the index-th heading, scrolls it into view and returns true (out of range:
false, nothing changes). `EditorInterop.HeadingsAsync`/`ScrollToHeadingAsync`; .NET reads the list with
`OutlineHeading.Parse` (all or nothing: a malformed entry, a level outside 1-6 or more than `MaxHeadings` (1000)
gives none) and sends JS only an integer index. A clicked `[[Plan#Goals]]` resolves through
`DesktopState.ResolveLink`; another note goes to `NoteEditor.OnOpenHeading` -> `Main.RequestOpen(name, heading)`
(saves first like any link; the new editor gets `Heading` and jumps once after its mount), while `[[#Goals]]` or a
heading of the open note jumps in place (no remount, unsaved text kept). The jump picks the first heading whose
text matches (`OutlineHeading.IndexOf`: trimmed, whitespace runs as one space, case ignored); none: the note stays at
the top and grey `<name> has no heading <heading>.` (both through `DesktopText.OneLine`). Job 1070: in a meeting note
(`MeetingNote.DayOf`), a heading that no shown one matches but that names the hidden title line
(`NoteTitleLine.Names`: the date, or title and date) scrolls to the top of the note, with no `has no heading` line.
**A link to a missing note** (job 233) with a non-empty note part goes to `NoteEditor.OnCreateNote` with the target as
written (no brackets); `Main.CreateLinked` saves first (`KeptUnsaved`; a failed save asks `Discard changes to <name>?`
with the target in `pendingLink`), keeps the `running` gate, calls `DesktopActions.CreateLinkedNote` and opens the
note through `ShowDaily` (accent `Created <name>`, else the red one-line refusal). Without an `OnCreateNote` delegate
the editor still shows grey `No note named <target>.`. Job 1170: a `#` can be part of the name or start a heading, so
for a target with one `Main.CreateLinked` first calls the read-only `DesktopActions.CheckLinkedNote`. A note that is on
disk by now just opens; otherwise nothing is saved or written and a `ConfirmDialog` (`linkAsk`) asks `No note for this
link yet. Which one do you want to create?` with `Create "C# notes"`, `Create "C"` and Cancel (focus on Cancel; the exact
full names, one line, wrapped and never cut). A name that isn't allowed is not offered: with one left the question is
`No note for this link yet. Do you want to create it?`, with none there is no dialog but the red `No note was created.
<reason>`, the refusal of the part before the `#`. Only the chosen button saves the open note and creates, as above. The
question closes when the open note locks, and gives way to `Discard changes to <name>?` when the window is closed and
the save fails. `OutlinePanel` (`nav.outline-panel`) sits in `Main`'s right sidebar after
`DayAppointmentsPanel` in `aside.todos-region`, before `TodoPanel` (job 210). From
`OutlinePanel.MinHeadings` (3) headings on it shows the visible title `Outline` (`h3#outline-heading`, styled like
To review's), which names the nav through `aria-labelledby` (job 1169), then in `div.outline-links` one
`button type="button"` (`outline-item level-<n>`, plain text) per heading; a click calls `scrollToHeading` with its
index and never takes focus by itself. The nav is a rounded `--panel` box on the sidebar's `--background` card, at
most 40vh high with its title: in a long outline only `.outline-links` scrolls, the title stays and each link keeps
its height (`flex: none`). `ThemeContrastCssTests` (jobs 798, 1169) checks that `--panel` differs from `--background`
and that the title (`--grey`) and the links (`--accent-strong`) reach 4.5:1 or more on it, in Light, Dark (chosen or
from the system), Cream and the presets.

## Sidebar appointments

**Sidebar appointments** (job 214): `DayAppointmentsPanel` (`section.day-appointments`, `aria-label="Appointments"`)
is the first child of `aside.todos-region`'s `div.sidebar-panels` (job 490) in every state. Its `h2.day-appointments-day` reads `Today` for
`Snapshot.Today`, else `dddd, d MMM yyyy` (invariant, job 289), `title` always the full `dddd, d MMMM yyyy`;
icon-only `button.day-prev`/`day-next` (`Previous day`/`Next day`) step the day, disabled at 1900-01-01/2100-12-31 (the chosen day is in memory only; back on today it follows the
snapshot). Job 289: the `h2` holds one `button.day-appointments-open` (`aria-haspopup="dialog"`, `aria-expanded`)
that toggles a `DayPicker` (see Top bar) inside the section, on the shown day, with `button.day-pick-today`
(`Today`); a pick or Today shows that day as the arrows do and closes it; Esc, the backdrop, a pick and Today give
the focus back to the heading button (`DayAppointmentsPanel.OpenButtonReference` for tests). Its days carry the note
and appointment markers of job 1171 (see Top bar). Its arrows and Page keys move the focus day without scrolling the
sidebar or page, as in the top bar (job 948, `wwwroot/keys.js`). The bar always holds only
the arrows and the heading; off today the last child of the section, after the list and status lines, is
`button.day-today` (`Today`, `title` `Back to today`), which shows today (job 603, so the
arrows never move). CSS: the section is `position: relative`, its `.day-pick` centred under the bar (`max-width: 100%`, z-index above the top bar's icons). It lists `DesktopState.DayAppointments(day)` (calendar files plus the feed's cached copy through
`ReadCache` + `CurrentView.FeedEvents`, never a download; `Task.Run`, never throws, with the state's UTC clock in
`Zone` as `LocalNow`) through `AppointmentList.Shown` (Core, pure: on today the last past appointment, `End <= now`,
last in `CalendarStore.Day` order, plus every one not yet past; other days all) as `button.appointment-item`
(`CurrentView.Time` for that day, `OneLine` title or `(no title)`); grey `No appointments.`, red
`Can't read calendar/<file>`; it reloads on `State.Changed` keeping the rows, a day change shows `Loading…`. `StateComponent.OnDisposing` is the hook to drop extra subscriptions. A click
goes to `Main.OpenAppointment` (save first, else `Discard changes to <name>?`; Discard drops the note and shows the page
over the placeholder): `Page.Appointment` shows `AppointmentPanel` (`section.page.appointment-page`, `h2` title, icon-only × `button.close`, `h3 Notes` above every state, the list `aria-labelledby` it;
the outline is hidden, opening any note closes it). Same-titled appointments (ordinal) on the day share one page (a
second click keeps it, no reload). It lists `DesktopState.AppointmentPage(title, day)` (`MeetingPrep.Related(...,
max: null)` over the title and the union of the attendees of those appointments; `Sync`, `NoteTags()`, `List()`
under `indexGate`; any failure gives `IndexUnreadable`, red `Can't read the related notes.`) as `note-button`s
(shown title, full name in `title`, grey `.matches`) through `RequestOpen`; job 483: above Topics (right after the panel
bar), when `AppointmentPageView.People` (`MeetingPeople.For` over those appointments, read before the index, so also
set with `IndexUnreadable`) isn't empty, `section.appointment-people` (`h3` `People` labelling its `ul`) has one
`li.meeting-person` each: `button.person-link.note-button.cut` (name through `OneLine`, also in `title`) and grey
`span.role` `Organizer`/`Required`/`Optional`; a click calls `OnPerson(name)`, which `Main` wires to `OpenMention`; with none (and no appointment on the day,
grey `No related notes.`). Job 395: `button.create-note-link` `Create a new note` follows the list too, whenever
related notes are listed or the appointment is on the day (not with `Loading…` or the red line). A click checks
`DesktopState.MeetingNoteExists(first)` (`MeetingNote.Exists`: today's `Meetings/<part>/yyyy-MM-dd` or the legacy
name; off the UI thread, false on any error): missing, it runs the `/meeting` steps (`Main.CreateAppointmentNote`,
the first such appointment re-read through `DayAppointments`) and opens the meeting note with accent
`Created <name>`; present, it shows `div.create-note-entry` below the list: `input.create-note-title`
(`aria-label`/placeholder `Note title`, `maxlength` 200, prefilled with `MeetingNote.TitlePartFor`, focused),
`button.create-note-confirm` `Create note` and `button.create-note-cancel` `Cancel`. Enter or Create calls
`DesktopActions.CreateAppointmentNote(first, title)` (job 397; with no appointment of the title on the day a
midnight stand-in with the page's title): the note goes under the appointment page `Meetings/<TitlePartFor>`, the
parent of the dated notes; the title is checked first (`ValidateTitle` text, nothing written), a sensitive
top-level `Meetings` is Refused/`Locked` `Meetings can't have subpages. Nothing was done.`, then
`MeetingNote.EnsurePage` (missing `Meetings`/`Meetings/<part>` created as `Ensure` does, existing ones reused in
any case) and `CreateSubpage`'s code with its texts (a sibling, the dated note included: `Note <name> already
exists.`), in one `Run`; Done closes the field and `OnCreated` goes to `Main.AppointmentNoteCreated`
(`RequestOpen`, so a dirty editor asks first, then accent `Created <name>`); a refusal shows the red
the status bar and keeps the field, its text and focus. Esc or Cancel closes it with
nothing written and focuses the link again; a second click while open focuses the field.

**Earlier meetings** (job 661): between Topics and `MeetingTodosPanel`, when `AppointmentPageView.Earlier` isn't empty
(never with `Loading…` or the red index line), `section.series-history` (its `h3` `Earlier meetings` inside it, so
`.appointment-page > h3` stays `Notes` alone, labelling `ul.series-notes`) lists the series' earlier meeting notes,
newest first: the first 20 (`MaxEarlierShown`, a front-end constant) as `li` > `button.series-note.cut` with the
day as `yyyy-MM-dd` (invariant), the full name through `OneLine` in `title`, `aria-label`
`Open meeting note <date>`, an accent focus ring, and a click calling `OnOpen(name)`
(no `note-button` class); past 20 a last grey `li.series-more` `… <n> more`. `DesktopState.AppointmentPage` reads
them after the index block with Core's `MeetingSeries.Earlier(listed, same, day, readDay)`, `readDay` being the
`NextMeeting` sources (files, the feed cache read once per load, Outlook when on; never downloads); a failure there
gives none and changes nothing else. The rule: the series Uids are the non-null `Uid`s of the day's appointments with
the title (none: empty, nothing read). A candidate is a listed note dated `d` before the day that is the meeting note
(`MeetingNote.IsNoteOf`, new `Meetings/<part>/yyyy-MM-dd` or legacy `yyyy-MM-dd <title>`, ignoring case) of one of
those appointments moved to `d`. The distinct candidate days are read newest first, once each, at most
`MeetingSeries.MaxDays` (100; older ones are neither read nor listed); a candidate counts when its day has an
appointment with a series Uid (ordinal) whose meeting note it is. Ordered by day descending, then name ignoring case;
`SeriesNote(Name, Day)` is raw and its `ToString()` is only the type name. Uids are never shown.

## Vacation handover

**Vacation handover** (job 998): in the Sidebar appointments section, after the list and status lines and before
`button.day-today`, `button.handover-open` (`Vacation handover…`, `aria-expanded`) opens or closes
`div.handover-form` (`role="group"`, `aria-label="Vacation handover"`): two date boxes `input.handover-from` (`From`)
and `input.handover-to` (`To`), both on the panel's shown day each time the form opens (`@onchange`, no `@bind`),
`button.handover-create` (`Create`) and `button.handover-cancel` (`Cancel`, closes it with nothing written). Create
calls `DesktopActions.CreateHandover(from, to)`; an emptied date box gives the red `Pick a From and a To date.` with
nothing called. Done (created, or an existing note) closes the form and `OnOpenNote` (`Main.RequestOpen`, so a dirty
editor asks first) opens the note; a refusal or failure shows its fixed text as `p.red.handover-status` and keeps the
form open. CSS classes in `app.css` (`.handover-*`).

`CreateHandover` first runs Core's pure `Handover.Check`: From after To is Refused `From must be on or before To.`,
more than 42 days (`Handover.MaxDays`, each day is one Outlook read) Refused `Pick at most 42 days.`, nothing written.
Then `Handover.Ensure(notes, from, to, compose)` (the `Briefing.Ensure` pattern): a sensitive top-level `handover` is
Refused `handover is sensitive, so no handover note can be written.`; an existing `handover/<from>-<to>`
(`Handover.NameFor`, `yyyy-MM-dd-yyyy-MM-dd`, invariant) is Done/`Unchanged` without composing and is never changed;
otherwise a missing `handover` is created (`# handover\n`) and the page through `CreateChild`. A write failure is
Failed `Can't write handover/<from>-<to>.`, never an exception message. Nothing is sent, shared, launched or
notified, and the calendar, the feed and Outlook are only read.

The text comes from `DesktopState.HandoverFor(from, to)`, which runs Core's `Handover.Read` (a plain `HandoverData`
record whose `ToString()` is the type name; never throws, an unreadable source is a flag) under `indexGate` with the
state's clock in the calendar zone, each day read as `ReadDay(d, OutlookDay(d).Items, cached)` (files, the feed's
cached copy, Outlook when on; never downloads), and `Handover.Compose`, which only formats:
`# <from>-<to>`, `Handover for <from> to <to>.`, then, each after a blank line:

- `## Open todos`: the open entries of `NoteTodos.Merge(todos.json, note todos)` that are not waiting-for, as
  `- <text> (due <date>)`; a note todo adds `, in [[<note>]]` inside the brackets, an undated one shows only
  `(in [[<note>]])`.
- `## Waiting for`: the open entries `WaitingFor.TryParse` accepts, as `- <Person>: <rest> (follow up <date>)`, a
  note todo with its note the same way.
- `## Meetings`: every appointment that is not all-day and overlaps a day of the range, once each (ordinal title,
  start and end), by start, as `- yyyy-MM-dd HH:mm–HH:mm <title or (no title)>`.
- `## Work items`: `- [[items/<n>]]` by number for each `n` mentioned by a note changed in the 14 days up to now
  (`Handover.RecentDays`, the file's last-write time); a changed `items/<n>` page counts for `n` itself.

An empty section says `- None.`; an unreadable source is one fixed line (`- Can't read todos.json.`,
`- Can't read the notes.`, `- Can't read the calendar.`). Outside text is cleaned to one line (`SafeText.Clean`,
`\n` to a space) and note links go through `NoteLinkText.Format`. Nothing private gets in (`WorkItemView`'s
`leaveOutPrivate` rules): a todo with a `#private` line, a note todo of a private note or of a note under one
(`PrivateText.IsPrivateName` over `NotesWithTag("private")`), a private note's work items, work items on private
lines (blanked first) and a private `items/<n>` page are left out, and each `[[link]]` to a private note, or to a
missing note under one (job 1115), becomes `[[private note]]` (every link when the notes can't be read). The note is a
snapshot written once and never updated.

## Meeting todos

**Meeting todos** (job 287; the desktop has no `/current`, so the appointment page stands in for it and for the
appointment's menu; `context current` is unchanged): `MeetingTodosPanel` (`section.meeting-todos`, `h3 Todos`) sits
on the appointment page below the topics and, in `Main`, above the editor of a note named `Meetings/<part>/yyyy-MM-dd`
(`DesktopState.MeetingNoteDay`). It reads `DesktopState.MeetingAppointments(day, title, noteName)` on `Task.Run`
(the day's appointments with the title, or those `MeetingNote.IsNoteOf` the note; none renders nothing) and
`MeetingTodos(appointments)` (the snapshot's open todos whose `Meeting` `Matches` one, `List()` order). The first
appointment without a usable Uid gives grey `This appointment can't hold todos.` and no controls. Else, in keyboard
order: `input.meeting-todo-text` (placeholder and `aria-label` `Todo for this meeting`, max 200) and `Add`
(`Actions.AddMeetingTodo(first, text)`: due the first's date, tied to it), `select.tie-todo` (`Tie an open todo…`,
then the untied open todos; a choice runs `Actions.TieTodo(id, first)`), then each tied todo's checkbox (done at
once, with the status-bar Undo) and `button.push-todo` `Push to next meeting`: `DesktopState.NextMeeting(todo)`
(`MeetingLink.NextOccurrence` over files, the feed cache, never a download, and Outlook when on) and `TieTodo` to
it, accent `Moved to yyyy-MM-dd.`; with none, `No next meeting found. Pick another appointment:` and
`button.pick-meeting`s (`yyyy-MM-dd HH:mm Title`) of `UpcomingAppointments(today)` (today..+13, with a Uid) minus the
current occurrence, or grey `No other appointments in the next 14 days.` A todo done or gone meanwhile is red
`The todo list changed. Nothing was moved.` (`TieTodo` writes nothing). `TodoPanel` shows a tied todo's
`MeetingLink.Title` as grey `span.todo-meeting` (cut, full title in `title`) and grey `Meeting cancelled or moved`
for ids in `DesktopSnapshot.MeetingHints`: open tied todos due today..+100 whose occurrence is `Missing`, an
`outlook:` Uid only from an `Ok` Outlook read of the day, any other from the files plus the cached feed when no
calendar file is unreadable (without a cache, only a Uid the files have); never a download. Job 1089: a click on a
todo's text or Enter on its checkbox opens its details (`TodoDialog`, docs/desktop.md); so do the series rows below.

**Other meetings in this series** (job 1061): on the appointment page only (`MeetingTodosPanel`'s `ShowSeries`; the
panel above a meeting note leaves it out), the panel ends with the todos of the series' other occurrences under
`h3 Other meetings in this series`. `DesktopState.SeriesTodos(appointments, doneWanted)` reads `todos.json` and
`todos-archive.json` on `Task.Run` and `MeetingSeriesTodos.Select` (Core) picks those whose `Meeting.Uid` is one of
the page's appointments' (ordinal; titles are never compared) and that match none of these appointments. Each row
shows the text and, below it in grey, the occurrence's stored date (`Meeting.Day`, not the due date). The open ones
(`ul.series-open-todos`, earliest occurrence first) have the same checkbox and `Push to next meeting` as above. The
done ones (`ul.series-done-todos`, latest done first) have no checkbox (their text is a
`role="button"`; Enter and Space open the read-only details, job 1089) and sit in a group behind
`button.series-done-fold` `Done (<count>)`, folded each time a page opens; unfolded it shows 20 rows and
`button.series-done-more` `… <n> more` adds the next 20; when the last rows show, the focus moves to the Done button.
A series row's `Push to next meeting` also names the occurrence's date in its accessible label. A todo open in
`todos.json` with a done copy in the archive counts as open only. A row, open or done, shows grey `Meeting cancelled or moved` by the `MeetingHints` rules
(`HintCheck`), past days too: there a Uid other than `outlook:` also needs an event with it that starts on or before
the day, since a calendar that no longer reaches that far back says nothing. At most 100 distinct days are checked,
those nearest today first. An unreadable archive is red `Can't read the todo archive.` and an unreadable `todos.json`
red `Can't read the todos.` in the block. Without such todos, or without a Uid, nothing of the block shows. Opening,
unfolding and `more` write nothing.

`NoteEditor` renders none: it reloads the list after the mount, after every `Done` save (auto or explicit),
`ReloadAsync` and `ShowSavedAsync` and reports each through `OnOutline` (empty when disposed or locked); `Main` keeps
the current editor's latest list (each editor's callback carries the generation it was rendered with, so a report
from an older editor is ignored; its receiver is no component, so only a changed list renders `Main`; opening
another note, closing or locking clears it), hides it while a page or the
search panel is shown, and `OnJump` calls `NoteEditor.JumpToIndexAsync`. An editor that didn't start, an unreadable
note or failing `headings` shows none, and a locked sensitive note's outline goes with its editor (its headings are only ever read from the unlocked editor, never indexed).

## Outlook

**Outlook** (job 217, Windows with classic Outlook only): `IOutlookSource` (`Availability()` `Unsupported`/
`NotInstalled`/`Available`; `Appointments(day, zone)` gives `OutlookRead<T>` with a
kind `Ok`/`NotRunning`/`Denied`/`Failed` (`Off`: consent withdrawn before the call, job 476) and the items, never
an exception text; `Oldest(today, zone)` for the journal, the date of the oldest visible appointment up to today
(only each item's `Sensitivity`, `Start` and `AllDayEvent` are read); `RecentMail(sinceUtc, max)` for
the Mail digest, below; job 1171: `Month(first, days, zone)`, the number of visible appointments on each day, for the
month calendar's markers; job 1004: `FlaggedMail(max)` and `OpenMailById(entryId)` for flagged mail, below. Job 223
removed the old mail panel. The Mail digest's read and the flagged-mail read are the only Inbox reads: opt-in, the
digest only on a click of Read mail, private items skipped, `Body` capped only in the digest). `Program.cs` is the
only file naming `OutlookComSource` (Windows; elsewhere `UnsupportedOutlookSource`), and only `OutlookComSourceTests`
does, calling only `ReadAppointment`, `ReadStart`, `ReadMonth` (job 1171), `ReadFlagged` (job 1004) and `KindOf` with
fake items (job 311; every other test uses `FakeOutlookSource`: availability, kind and items per call, call counts,
`Throws`, a `ManualResetEventSlim` gate released on dispose). `OutlookComSource` is late-bound (`dynamic`, no interop
package), attaches only through `ole32!CLSIDFromProgID` + `oleaut32!GetActiveObject` (never
`Activator.CreateInstance`, never starts Outlook), reads only `Sensitivity`, `Subject`, `Location`, `Start`, `End`, `AllDayEvent` and (job 483, after the private
check) `Organizer`, `RequiredAttendees`, `OptionalAttendees` of the default Calendar (9; `Sort("[Start]")`,
`IncludeRecurrences`, `Restrict` built only from the day; job 950: every `Restrict` date is the current culture's
short date and time on its Gregorian calendar, so th-TH writes 2026, not 2569, else, when the culture has no
Gregorian calendar or the text would hold a `'`, the invariant `MM/dd/yyyy HH:mm`; `OutlookFilterDate.cs`,
`OutlookFilterDateTests`), walks `GetFirst`/`GetNext` (never `Count`; 500 items; `ReadMonth` 2,000, and reaching that
is `Failed`, since its counts would be wrong), converts machine time to the calendar zone and `FinalReleaseComObject`s
every COM object; it writes nothing (no `.Save(`/`.Send(`/`.Delete(`/
`.Move(`, no flag change; `.Display(` only in `OpenMail` and `OpenMailById`) and reads no `HTMLBody`/`Recipients`/`SenderEmailAddress` (and `Body` only
in the Mail digest's capped read and, job 986, in `HasTeamsLink`, below), and has no exemption from any other source scan. Private items (job 227, always on, no setting): `ReadAppointment` reads
`Sensitivity` first and skips the item, before reading anything else of it, unless `OutlookSensitivity.IsPrivate`
sees a number equal to 0 (Normal) or 1 (Personal); Private (2), Confidential (3), any other or unreadable value is
hidden (fails closed; `OutlookSensitivity.cs`, `OutlookSensitivityTests`). An item whose `Sensitivity` or any
other read property throws a `COMException` (job 311) is skipped as hidden in `ReadAppointment` and `ReadStart`,
nothing of it is shown, and the read stays `Ok`; read-level errors (attach, folder, `Restrict`, walking) still map
through `KindOf` to `Denied`, `NotRunning` or `Failed`. `ReadMonth` (job 1171) skips the same
items and reads only `Sensitivity`, then `Start`, `End` and `AllDayEvent`. Attendees (job 483, `OutlookAttendees.cs`,
pure, `OutlookAttendeesTests`): `Names(list)` splits Outlook's `;` display names, trims and `PersonParser.Normalize`s
each, dropping empty, invalid and any `@` entry (`null` = none); `Name` filters `Organizer` the same way; `People`
gives `Attendees` = required then optional names, `OptionalAttendees` = the optional ones. On = `SettingsStore.ReadOutlook()` (exactly `"outlook":{"enabled":true}`;
anything else or a broken file is off) and `Available`; off asks the source nothing. `DesktopState` caches each
day's appointments (one `OutlookCall` with its start time under `outlookGate`; a running call is shared,
a finished one kept `OutlookCacheAge` = 5 min by the UTC clock), waits at most `OutlookTimeout` (10 s, ctor
parameter) and maps the result to `OutlookStatus` (`Off`, `Ok`, `NotRunning`, `Denied`, `Failed` incl. a throwing
call, `TimedOut`). Job 949: at most one tracked Outlook call runs at a time (`outlookInFlight`, cleared when the
call itself ends, not at the timeout; `OutlookBusy`): while one runs, a read of another day, `MailDigest` and a
journal history read and (job 1004) a flagged-mail read give `TimedOut` at once and start no thread, a read of the same day joins the running call,
and `ForgetOutlook` keeps the tracker. Job 1171: `OutlookMonth(start, shown)` caches one tracked call per shown grid
(same age and timeout); while another read runs it asks nothing and gives `null`, and the calendar asks again for the
month then shown when that read's end changes the state. A day read that meets a running month read gives `TimedOut`
until that refresh. `OpenMail` and `OpenMailById` stay outside it. The end of a tracked call refreshes the state
once (`RefreshAfterOutlook`, only after a first refresh; `OutlookSettled()` waits for it in tests). The snapshot
never waits for Outlook: `Build` and the meeting hints use `CachedOutlookDay`, which starts a missing or stale day
read and shows the finished result, else the day's last finished read kept while a newer one runs, else `TimedOut`.
Outlook's appointments join the feed's through `CurrentView.Build(..., extra)` /
`CalendarStore.Day(d, extra)` in the snapshot, `DayAppointments` and `AppointmentPage`; `DayAppointmentsPanel`
shows `p.outlook-status` (`OutlookStatusLine`: grey `Outlook isn't running. Start it to see its
appointments.`, red `Can't read Outlook (access denied).`/`(error).`/`(timed out).`); it is the last Outlook panel in
`aside.todos-region` (the Mail panel was removed in job 223). Settings: `h3` `Outlook` between the calendar and the key (grey `Outlook is only
available on Windows.` / `Classic Outlook isn't installed. The new Outlook can't be read; use a calendar link
instead.`, else the checkbox `input.outlook-enabled` `Read calendar from Outlook` and grey `Outlook may ask
whether Context may access it. The morning briefing saves today's appointments in a file in the briefings folder.`,
job 932); `DesktopActions.SetOutlookEnabled(on)` (`SaveOutlook`, then `ForgetOutlook`; Done
`Outlook on.`/`Outlook off.`, Refused when turning on without `Available`, Failed `Can't read settings.json. Nothing
was saved.` for a broken file); under the Mail digest checkbox the flagged-mail checkbox (job 1004, below). Nothing
from Outlook is stored on disk except in the morning briefing and the flagged-mail inbox lines (job 605:
when the page is created with Outlook on, its appointments of the day, titles, locations and times, go into
`briefings/<day>.md`, see docs/desktop-editing.md); the CLI, `review`, the daily note and the standup don't read it.

## Flagged mail

**Flagged mail to the inbox** (job 1004, Windows with classic Outlook, off by default): every mail flagged in the
Outlook Inbox (only the Inbox, flag status flagged) becomes one `inbox.md` line, once:
`- <yyyy-MM-dd HH:mm> Mail from <sender>: <subject> (received <yyyy-MM-dd>) [Open in Outlook](outlook:<EntryID>)`
(`FlaggedMailLine.cs`, pure). On = `SettingsStore.ReadFlaggedMail()` (exactly `"flaggedMail":{"enabled":true}`;
anything else or a broken file is off) and the Outlook setting and `Available` (`DesktopState.FlaggedMailOn`).
Settings: under `input.mail-digest-enabled` the checkbox `input.flagged-mail-enabled` `Add flagged mail to the inbox`
and grey `Adds sender, subject and date of each flagged Inbox mail once. Needs Read calendar from Outlook. Nothing is changed in Outlook.`;
`DesktopActions.SetFlaggedMailEnabled(on)` (Done `Flagged mail on.`/`Flagged mail off.`, Refused
`Outlook can't be read on this computer.` when turning on without `Available`, Failed `Can't read settings.json.
Nothing was saved.`). `OutlookSettingView.FlaggedMailEnabled` shows the stored value.
Read: `IOutlookSource.FlaggedMail(max)` (`OutlookComSource`: Inbox (6), the fixed filter `Restrict("[FlagStatus] = 2")`,
`Sort("[ReceivedTime]", true)`, `GetFirst`/`GetNext` up to `Math.Clamp(max, 0, MaxMails)`; `ReadFlagged` reads
`Sensitivity` first and skips private items, then only `EntryID`, `Subject`, `SenderName`, `ReceivedTime`; never a
body, never a flag change). `DesktopState.FlaggedMail()` is a tracked read (job 949; at most
`FlaggedMailMax` = 200, `OutlookTimeout`, `TimedOut` at once while another tracked read runs).
Write: `DesktopActions.AutoFlaggedMail()`, called only by `Program.cs` (once at start after the first `AutoWrites`,
then every `FlaggedMailInterval` = 5 min): when on, it reads before it takes the action lock, then adds, oldest
received first, every mail whose EntryID is valid (`FlaggedMailLine.IsEntryId`: 2 to 512 hex digits, even length)
and is neither in `flagged-mail.json` nor linked in the inbox text, through `Inbox.Capture` (received date in the
state's zone), and saves `flagged-mail.json` once with the added ids appended; one refresh when a line was added.
A sensitive inbox, a broken `flagged-mail.json` or a read that is not `Ok` adds nothing and writes no file; a too
large or changing inbox stops and keeps the ids added so far. Unflagging a mail leaves its line; a line removed in
triage is not added again while the mail stays flagged.
Remembered ids: `<root>/flagged-mail.json` = `{"ids":["…"]}` oldest first (`FlaggedMailIds.cs`): `Read()` (missing =
empty; a folder, over 256 KiB, broken JSON, more than 2000 ids or a non-EntryID throws `FlaggedMailIdsException`),
`Save(ids)` keeps the last `MaxIds` = 2000 (and drops more of the oldest while the file would be over 256 KiB),
written through a private temp file and a move.
Line text: sender and subject are outside text and made inert: `SafeText.Clean`, controls and whitespace to one
space, every word holding `@` becomes `…` (no mail address in `inbox.md`), `MailDigest.Inert` (tags, `[[`, `@[`),
`[` `]` `<` `>` to `［` `］` `＜` `＞` (no link or autolink), trimmed and cut (sender 100, subject 200, never inside a
surrogate pair); empty gives `unknown sender` / `(no subject)`.
Open: a Mod-click on the line's `outlook:` link (editor `mailHref`, see Web links) calls
`DesktopActions.OpenWebLink`, which hands an href `FlaggedMailLine.TryParseLink` accepts to
`DesktopState.OpenMailById` (like `OpenMail`: outside the tracker, consent at start and end) and
`IOutlookSource.OpenMailById` (`GetItemFromID`, `Sensitivity` first, private or not found `0x8004010F` = none, then
`Display()`): Done, or Refused `Can't find this mail in Outlook.` / `Outlook isn't running. Start it to open this
mail.` / `Turn on Outlook in Settings to open mail.`, else Failed `Can't open this mail in Outlook.`.
Tests: `FlaggedMailActionsTests`, `FlaggedMailIdsTests`, `FlaggedMailLineTests`, `OutlookComSourceTests`
(`ReadFlagged`), `OutlookSettingsActionsTests` (the checkbox), `WebLinkBundleTests` (the click) and the
`DesktopSourceTests` scans.

## Teams calls

**Teams call notifications** (job 986, off by default): Context tells that a Teams call starts from the start time
of a timed appointment that has a Teams join link; it watches no window or process of Teams or any other app and
needs no new macOS permission. `TeamsLink.Has(text)` (Core, `TeamsLinkTests`) looks in the first
`TeamsLink.MaxScan` (65536) characters for `https://teams.microsoft.com/l/meetup-join/`,
`https://teams.microsoft.com/meet/` or `https://teams.live.com/meet/` (ordinal, ignoring case). `Appointment.TeamsCall`
(not part of `Equals`) is set by `IcsParser` from `LOCATION` or the first `DESCRIPTION` (unescaped, folded lines
joined), copied to every occurrence of a series, and by `OutlookComSource.ReadAppointment` from `Location` or, only
when that has none and after the private check, from `HasTeamsLink(item)`: `Body` read once, cut to `MaxScan`,
only the bool kept, a throwing `Body` counts as no link. Neither the description nor the body is stored or shown.
On = `SettingsStore.ReadCallNotify()` (exactly `"calls":{"notify":true}`; anything else or a broken file is off).
Each reminder tick (`DesktopActions.AutoReminders`, the todo reminders first, their result kept) runs `CallsNow`:
for each of today's appointments (`DesktopState.CallDay`: the feed and `CachedOutlookDay`, never waiting for
Outlook, merged like the sidebar, so a call in both is one) that has `TeamsCall`, is not all-day and whose start is
at most `CallWindow` (5 min) ago and not after its end, it raises one `INotifier.Show("Context", "Teams call
<HH:mm> <one-line title>. Open its note in Context.")` (`DesktopActions.CallText`) and offers the call in the app
(`DesktopState.OfferCall`, then one refresh). The calls already raised are kept in memory by title and start (a
throwing `Show` still marks the call; a restart within the window can raise it once more); nothing is written.
The system notification can't report a click, so `Main` shows the offer `div.call-offer` (`role="status"`, accent
`Teams call started: <title>`, buttons `Open meeting note` and `Dismiss`); it never opens, focuses or raises
anything by itself. `Open meeting note` runs the `/meeting` steps for that call (a dirty editor is saved or asks
first): `OpenMeetingNote` opens the meeting note, creating it with `MeetingNote.Ensure` when there is none
(`CallOfferTests`, `CallNotifyActionsTests`). Settings: `h3` `Teams calls` between Outlook and Pasting with the
checkbox `input.call-notify` `Notify when a Teams call starts` and grey `Uses the start time of appointments with a
Teams link. Context doesn't watch Teams.`; `DesktopActions.SetCallNotify(on)` (`SaveCallNotify`; Done `Teams call
notifications on.`/`off.`, Failed `Can't read settings.json. Nothing was saved.` for a broken file).

## Mail digest

**Mail digest** (job 286, opt-in, no model): `MailDigest.cs` (Core, pure): `MailMessage(Subject, Sender, Received
UTC, MessageClass, Body)`, `MailSuggestion(Kind, Text, Due?, Title?, Source)` with `MailSuggestionKind`
`Todo`/`FollowUp`/`MeetingNote`, and `MailDigest.Suggest(messages, today, hidden)`: newest mail first; a
`MessageClass` starting with `IPM.Schedule.Meeting.Request` (ordinal, any case) gives only a MeetingNote whose
`TitleFor(subject)` turns path characters and controls into spaces, collapses and trims, cuts to 100 (never inside
a surrogate pair), strips leading/trailing dots and spaces and a trailing `.md`, else `Mail note`; any other mail
gives up to 3 Todos for sentences (split after `.`/`!`/`?` before whitespace or the line end) starting with
please/can you/could you/bitte/kannst du/könntest du (then a non-letter), controls removed, cut to 200, plus one
FollowUp `Reply to <Sender>: <Subject>` (same cleaning, due today + 2) when a body line ends in `?`; deduped by
kind and text, at most 50 (`MailDigestTests`). Job 897: an invisible character in a subject, sender or body
becomes `�` in every suggestion text and title. `OutlookComSource.RecentMail` reads the Inbox (6) only: `Restrict`
on `[ReceivedTime]` from the date alone, `Sort("[ReceivedTime]", true)`, `GetFirst`/`GetNext` up to 200; `ReadMail`
reads `Sensitivity` first and skips private items, then only `Subject`, `SenderName`, `ReceivedTime`,
`MessageClass` and `Body` cut to `MailDigest.MaxBodyLength` (4000). On = `SettingsStore.ReadMailDigest()`
(`"mailDigest":{"enabled":true}`), the Outlook setting and `Available` (`DesktopState.MailDigestOn()`); Settings
has the checkbox `input.mail-digest-enabled` `Suggest todos from Outlook mail` under the Outlook checkbox
(`DesktopActions.SetMailDigestEnabled`, Done `Mail suggestions on.`/`off.`, Refused without `Available`).
`MailDigestPanel` (`Page.MailDigest`, palette `/digest`): grey `Turn on mail suggestions in Settings.` when off;
else `button.read-mail` `Read mail` is the only thing that reads (`DesktopState.MailDigest()`: 7 days, 200 mails,
`OutlookTimeout`, never cached, never on open or on a state change), `Reading mail…` meanwhile; while a tracked
Outlook call still runs (`OutlookBusy`, job 949) the button is disabled under the red timed-out mail line, then
`OutlookStatusLine.MailText` (NotRunning `Outlook isn't running. Start it to see its mail.`) or rows
`li.digest-row` (kind, text as one line, grey `Sender · yyyy-MM-dd HH:mm`, `button.digest-accept`/`.digest-dismiss`;
focus moves to the next row's Accept). `DesktopActions.AcceptSuggestion`: Todo `AddTodo(text, today)`, FollowUp
`AddTodo(text, due)`, MeetingNote `CreateWithText(Title, "# Title\n\nFrom mail by <Sender>, <yyyy-MM-dd>.\n")`
(Refused/Invalid with the `ValidateTitle` text, Refused/Exists with `ExistsText(Title)`); Done hides the row,
Refused/Failed keep it with a red status-bar line. Accepted and dismissed suggestions are hidden for the session in
memory only (`DesktopState.HideMailSuggestion`); no mail text is written, logged or cached in files, and the CLI,
`review` and the briefing never see it (`MailDigestPanelTests`, `MailDigestActionsTests`).

Job 916 keeps mail text inert: `MailDigest.Inert(text)` (Core) swaps each trigger of a tag, note link or mention for
a fullwidth lookalike no parser reads, one char for one, and changes nothing else: a `#` at the start or after
whitespace and followed by a letter or `[` (the rule of `TagParser.ScanLine`) becomes `＃` (U+FF03), every `[`
directly followed by another `[` becomes `［` (U+FF3B), so no `[[` is left, and every `@` directly followed by `[`
becomes `＠` (U+FF20). `TitleFor` runs it as its last step (so the suggested title, the file name and the `# title`
line agree; `C# notes` stays), and so does the todo and follow-up cleaning; `CreateMailNoteNow` runs it once on the
sender after `DesktopText.OneLine`, for both the `source::` line and the `From mail by` line. It runs after the
control and invisible handling, which is unchanged; notes and todos not made from a mail are not touched
(`MailDigestTests`, `MailDigestActionsTests`).

## Smart paste

**Smart paste** (job 244): `editor/src/paste.js` (DOM-free): `tableText` (CRLF/CR to `\n`, one trailing `\n`
dropped, 2-500 lines, equal tabs 1-49, no `|` in a cell; trimmed cells, header, `---` row), `loneLink` (trimmed,
one `http(s)` URL with a host, no whitespace, at most 2048), `smartPaste(state, text, plain)` (null for plain, a
non-paragraph or code; a table replaces the selection as its own paragraph; a link goes in as an unmarked placeholder
with meta `linkMeta`, see job 690 below), `linkTitleTransaction` (only while the mapped range still holds exactly
the unmarked pasted text and the block saves and parses back with the same link runs; `closeHistory`, one undo step),
test hooks `pastedMarkdown` and `titledMarkdown` (`SmartPasteBundleTests`). Job 435: `pastedImages(files, text)` gives the PNG/JPEG/GIF/WebP files only when `text/plain` is empty after trimming, else null; `handlePaste` asks it first and, with a list, sets `dropPos` to `selection.from` and sends them through `sendDrop` to `OnPasteImages` (no transaction, Shift ignored); test hook `pastedImagesJson` (`PasteImageBundleTests`). `view.js` `handlePaste` treats a paste as plain while Shift is held
(own keydown/keyup tracking, ProseMirror's rule incl. key 45), records each pasted link (`maxPendingLinks` 20,
mapped on every transaction) and calls `OnPasteLink(url)`; `setLinkTitle(element, url, title)` applies a title.
Job 690: a lone link goes in as the placeholder `[](<url>)` (`linkPlaceholder`: each `\`, `<` and `>` of the URL
escaped by a backslash), unmarked, with the caret between the brackets, so a typed title makes `[title](<url>)`. When
`!` or `\` stands right before the insert point (after the selection is removed), the bare URL goes in instead with the
caret after it. The transaction carries `linkMeta` (the URL) and `linkTextMeta` (the inserted text); `handlePaste`
records the range of that text, and `linkTitleTransaction(state, from, to, url, title, text)` applies a title only
while the range still holds exactly that text unmarked, moving a caret that was inside it to right after the new
link. With the setting off, a failed fetch, a page without a title or a sensitive note the placeholder stays.
Job 907: the title fetch never connects to a loopback, link-local, private, CGNAT, unspecified, multicast or
broadcast address (0.0.0.0/8, 10/8, 100.64/10, 127/8, 169.254/16, 172.16/12, 192.168/16, 224/4, 255.255.255.255,
`::`, `::1`, fe80::/10, fc00::/7, ff00::/8, IPv4-mapped forms checked as IPv4; `TitleAddress.IsRefused`), on the
first hop and every redirect hop, checked on the resolved address it connects to; it ignores the system proxy, and at
most 3 fetches run at once (`PageTitleFetcher.MaxConcurrent`; a wait for a slot counts in the 3 s). A refused or
capped fetch looks like a timeout: the placeholder stays, with no message and nothing logged. The check does not stop the
name lookup: the host name is still sent to the DNS resolver before its addresses are checked. Test
hooks `pastedTypedMarkdown(text, typed, start, cursor)` (paste, then type at the selection) and `titledCaret(url,
title)` (the caret's text offset after the title replaced the placeholder); `titledMarkdown` starts from the pasted
placeholder and has the edit `caret`.

## Web links

**Web links** (job 354): the `link` mark has `href, title, raw, dest, sig, inner` (and `ref`, job 977);
`markdown.js` wraps markdown-it's `link`/`autolink` rules (`sourceRule`) to keep the source (`raw`), the destination
as written (`dest`) and a signature of the link's content (`sig`); `href` is the destination unescaped but not
percent-encoded. The serializer (`linkSources`) writes an unchanged link run as its `raw`, and a renamed one as
`[<new text>](<dest as written>)` (`destination(href, title)` for a link without `dest`); reference links keep their
source too, and a renamed one keeps its reference (`[New][ref]`, job 977, see docs/desktop-editor.md "Reference
links"). `webHref(href)` (1 to 2048 chars, `http:`, `https:` or `mailto:`, no whitespace, control or invisible char (job 897: `hasInvisible`, a mirror of
`SafeText.IsInvisible` with the same Format ranges)) gates the input rule `webLinkRule` in `view.js` (on the
closing `)`, never in code, never after `!` or `\`; the outer marks carried over), the paste (`paste.js`
`linkedSlice`: each inline `[text](url)` of a normal paste becomes a link, a plain paste stays text) and clicks
(`linkClick(doc, pos, mod)`: an attachment PDF on any click `{kind:"attachment"}`, a `webHref` link only with Mod
(Cmd on macOS, Ctrl elsewhere) `{kind:"web"}`, which alone calls `OnWebLink`; job 1004: so does an `outlook:<EntryID>`
link `mailHref(href)` accepts (`outlook:`, any case, plus 2 to 512 hex digits, even length; `webHref` still refuses
it, so the input rule and paste never make one), which `DesktopActions.OpenWebLink` opens in Outlook, see Flagged
mail). Inline code typed around a link keeps
its source (`codeSource`). `toDOM` stays `span.link` with `title` = href (no live href); `editor.css` colours it
`var(--accent-strong)` with the underline. Test hooks `clickedLinkJson(markdown, mod)`, `pastedDocJson(text, plain,
start)`, `linkDomJson(markdown)`, `webHref` (`WebLinkBundleTests`, `RoundTrip/lossless/web-links.md`).
Job 918 (with #426): the title is `linkTitle(href)` in `schema.js`: the href as written, plus ` (host: <xn--…>)` (from
`new URL(href).hostname`) when the href starts with `http://` or `https://` (any case) and its written host (after
`//`, up to the first `/`, `?` or `#`) has a char above U+007F, so a look-alike host shows its punycode form; an ASCII
host, a mailto link and every other href keep the href alone, and so does any href when `URL` is missing or throws
(the plain Jint engine has no `URL`; `WebLinkBundleTests` gives one engine a test-only `URL` built on .NET's
`IdnMapping`). `WebLink.TryParse` runs every check on the href as given; for `mailto:` the `Uri` it returns is parsed
from Core's `MailtoLink.Clean(href)`, which keeps the scheme and address as written and, of the query, only the pairs
with a `=` whose name (after `Uri.UnescapeDataString`, any case) is `to`, `cc`, `bcc`, `subject` or `body`, in order
and with their encoding; `attach`, `in-reply-to`, unknown fields, pairs without `=` and empty pairs go, the `?` goes
when nothing is kept, and a `#` and everything after it are dropped (RFC 6068 defines no fragment). So a
Cmd/Ctrl+click and the Sources box's `Open` hand the launcher the cleaned link; the link is never refused for a
dropped field and no message says so. http and https links are opened unchanged (`MailtoLinkTests`,
`WebLinkActionsTests`).
An inline link with an empty label (`[](dest)`, such as an untouched paste placeholder) stays its source text (job
690): `sourceRule` swaps its tokens for one text token holding the exact source, so it saves back byte for byte and is
never read as an autolink; images (`![](…)`) are not affected, and a reference link with empty text (`[][ref]`)
stays its source text the same way (job 977).
`markdown.js` escapes no text (job 290; `RoundTrip/lossless/table.md`, `escaped-pipe.md`) but a lone backtick before
code (job 1122, see desktop-editor). Core `PageTitle.cs`:
`IPageTitleSource`, `PageTitleFetcher(handler, timeout)` (one GET, `Accept` HTML, 2xx, final URI http(s), media type
absent/`text/html`/`application/xhtml+xml`, first `MaxBodyBytes` 256 KiB, declared charset else UTF-8, first
`<title>` HTML-decoded, bidi controls removed, control/whitespace runs one space, cut to 200; user info or a padded URL refused; never
throws, never logs). `SettingsStore.ReadFetchTitles` (exactly `"paste":{"fetchTitles":true}`, a broken file
throws) / `SaveFetchTitles` (other keys kept). `DesktopState.FetchTitlesSetting()` (false on error) and
`PageTitle(url, token)` (null when off, cancelled or no source); `Program.cs` passes the handler from
`PageTitleFetcher.CreateHandler()` (`UseCookies = false`, no credentials, `UseProxy = false`, 5 redirects, a
`ConnectCallback` that drops every address `TitleAddress.IsRefused` refuses) with a 3 s timeout. `NoteEditor` handles `LinkPasted` only for a
plain mounted note (`LastTitleFetch` for tests) and cancels pending fetches on reload, `ShowSavedAsync` and dispose.
Settings `h3` `Pasting` (after Outlook): `input.fetch-titles` `Fetch page titles for pasted links`, grey hint;
`DesktopActions.SetFetchTitles(on)`: accent `Page titles on.`/`Page titles off.`, else red `Can't save
settings.json.` with the box back. Tests use `FakePageTitles` and `FakeHttpHandler` (`RedirectTo`). Manual check:
Cmd+Shift+V in WKWebView (README).

## Azure DevOps status

**Azure DevOps status** (job 992, #97): off by default. Settings `h3` `Azure DevOps` (after Repository folders) has
the checkbox `input.devops-enabled` `Show Azure DevOps status on work item pages and hovers` (grey hint), the URL field
`input.devops-url` with `Save URL` (Enter saves too) and the token field `input[type=password].devops-token` with
`Save token`: no value, never rendered back, the typed token dropped after a save, on close and on dispose, the field
built anew. A grey line says `A token is stored.` or `No token is stored.` (red for no key store or an unreadable
one), and `Remove token` asks `Remove the Azure DevOps token?` (`ConfirmDialog`). The one URL is
`"devOps":{"enabled":bool,"url":"..."}` in `settings.json` (`SettingsStore.ReadDevOps`, `SaveDevOpsEnabled`,
`SaveDevOpsUrl`; other keys kept); the token is never a key there. Core `DevOpsUrl.TryParse` accepts only
`https://dev.azure.com/<organization>[/<project>]` and `https://<organization>.visualstudio.com[/<project>]` (at most
400 printable ASCII chars, no userinfo, port, query, fragment, dot segment or second trailing `/`); `SetDevOpsUrl`
refuses anything else with `Not an Azure DevOps address. ...` and writes nothing. The token (1 to 256 chars, no
whitespace or control) lives only in the key store, through `ILicenceStore` and the real licence store classes with
`DevOpsTokenNames` (Keychain service `Context Azure DevOps token`, Windows target `Context/AzureDevOpsToken`);
`DesktopActions.SaveDevOpsToken` / `RemoveDevOpsToken(Confirmation)` are its only writers, with fixed texts that never
echo it (a store's `WriteRefusal`: `The token is stored only when Context runs as its own app, not through dotnet.`).
Every action clears the lookup's cache.
The token is bound to the URL it was saved with (round 3, human feedback): the key store entry is
`DevOpsTokenEntry.Format(<canonical URL>, <token>)` (URL, one space, token), `SaveDevOpsToken` takes the URL now in
`settings.json` and refuses with `Save the Azure DevOps URL first, then the token.` when there is no valid one. A
lookup sends the token only when `DevOpsTokenEntry.TokenFor` finds it saved for the setting's URL; otherwise (another
URL, for example from a graph folder someone else made or synced, or a bare token) nothing is sent and the page shows
the grey `The Azure DevOps token in Settings was saved for another URL. Save the token again for this URL.`
(`DevOpsStatusKind.TokenOtherUrl`, never cached), and Settings says `The stored token was saved for another URL. Save
it again for this URL.` (grey, `Remove token` still shown). Saving the token again binds it to the new URL.
On page open (`ItemPanel`, an item change in `OnParametersSetAsync`, never on a state change) and only while the
setting is on, the page starts a load it does not await (own `CancellationTokenSource`, cancelled on dispose; a
newer open or a closed page drops the result): grey `Loading Azure DevOps status…`, then at the top of the page
`div.devops-status` with the title (`span.devops-title.cut`, full text in `title`), the state and the assignee (grey,
`Unassigned` when none), all through `DesktopText.OneLine`; or one grey `p.devops-status` saying why, with no
`role=status` (`DesktopText.DevOpsFailureText`: no token, a token for another URL,
no key store, unreadable token, 5 s
timeout, 401/403 refused, 404 `Azure DevOps has no work item #<n>.`, a bad stored URL, anything else `Can't read the status from
Azure DevOps.`); with the setting off nothing shows, no key store is read and nothing is sent.
`DesktopState.DevOpsStatus(item, token)` (also for the editor's work item hover, job 1012, see Work item hover in
[desktop-editor.md](desktop-editor.md)) reads the setting first, then
`DevOpsLookup.LookupAsync`: a found item kept 5 minutes per (URL, item) on the clock (failures never kept), lookups
of one item at once share one request, then the key store is read (the token never kept), then one `GET
<url>/_apis/wit/workitems/<n>?fields=System.Title,System.State,System.AssignedTo&api-version=7.1` with `Authorization:
Basic base64(":" + token)` and `Accept: application/json`; only a 200 `application/json` of at most 64 KiB counts,
each field cut to 500 chars. `Program.cs` gives it `DevOpsLookup.CreateHandler()` (no cookies, credentials, proxy,
pre-authentication or redirects, so a 3xx is `Failed` and the header never follows one; `PageTitleFetcher`'s
connect step refuses every address `TitleAddress.IsRefused` refuses) and a 5 s timeout. Read-only: nothing is ever
written to Azure DevOps, and no text from the server or an exception is shown or logged. Tests: `DevOpsLookupTests`,
`DevOpsStatusTests` (`FakeHttpHandler.Json`/`Found`, `FakeLicenceStore`).

## Sources

**Sources** (job 660, Core `NoteSources.cs`): `NoteSources.Parse(markdown)` takes the `source::` pairs of
`AttributeParser.Parse` (fences skipped, repeats dropped) in note order and `Classify`s each value: the whole value
`#<n>` or `AB#<n>` (any case, `WorkItemParser.TryParseNumber`) is a work item; `mail: <sender>, <yyyy-MM-dd HH:mm>`
(prefix any case, split at the last `, `, sender trimmed 1 to 200 chars, invariant exact time, `Unspecified` wall
clock in the note's zone) a mail; `https://` (any case, at most 2048 chars, no whitespace or control char, absolute,
a host, no user info) a link; anything else text. `NoteSource(Kind, Text, Item, Url, Sender, ReceivedLocal)` keeps
the raw value and prints only its type name. `NoteSources.MailValue(sender, local)` is the value a new mail note
writes: `DesktopActions.CreateMailNoteNow` adds `source:: mail: <sender>, <time>` after the title (left out for a
blank or over-long sender). `DesktopState.Sources(name)` gives `SourcesView(Kind, Sources, MailOpenable, HasMail)` (Found or
Unreadable; never for a sensitive note), `MailOpenable` = a mail source and Outlook on, `HasMail` = a mail source
(job 932, from the note text only; false for Unreadable). `SourcesPanel.razor` sits
right after the editor in `Main`: `section.sources-panel` `aria-label="Sources"` with `h2` `Sources`, hidden while
loading, for a sensitive note and for a note without sources; up to 20 `li.source-row` (grey kind, `.source-text.cut`
with the line in `title`, a mail as `Sender · yyyy-MM-dd HH:mm`, all through `DesktopText.OneLine`), then a grey `+N
more`; red `Can't read the sources.` for an unreadable note. A link, a work item and (Outlook on) a mail get a
`button.source-open` `Open`; `DesktopActions.OpenSource(source)` opens a link through `OpenWebLinkNow`, a work item
through `OpenItemNow` (its page opens in `Main`), a mail through `DesktopState.OpenMail(sender, receivedUtc)`
(bounded by `OutlookTimeout`): `OutlookComSource.OpenMail` restricts the Inbox to the received minute (machine local
time), skips private items and `Display()`s the first whose sender name matches (ignoring case); the setting is
asked again when the queued call starts and ends (off then reads as off), and a call that timed out keeps running, so
a slow Outlook may still show the mail after the red line. Refusals and
failures are the panel's red line (`Can't find this mail in Outlook.`, `Outlook isn't running. Start it to open this
mail.`, `Turn on Outlook in Settings to open mail.`, `Can't open this mail in Outlook.`, `This source can't be
opened.`). The source key (default Ctrl/Cmd+Shift+O, see docs/key-bindings.md; no Alt)
opens the first openable source when a note is open and no page, dialog,
palette, switcher or action is in the way; without one the status bar says grey `Turn on Outlook in Settings to open mail.` when one of the shown sources is a mail
and Outlook is off (the setting off or Outlook not `Available`, `SourcesPanel.MailNeedsOutlook`, job 932), else grey
`This note has no source to open.`
Tests: `NoteSourcesTests`, `SourcesPanelTests`, `MainTests.Source*`, the `.Display(` scan in `DesktopSourceTests`.

## Mail files (.eml)

**Mail files** (job 1002, note editor only): dropping one `.eml` on the editor makes a note of its own. Core, pure:
`EmlParser.Parse(bytes)` gives a `MailContent` (subject, sender, To, Cc with display names only, never an address;
the date; the body, `text/plain` before `text/html`; the attachments) or `null` for bytes with no mail header block.
It unfolds headers (each value joined once, so the work stays linear in the size), decodes RFC 2047 words, RFC 2231 file names, quoted-printable and base64 bodies and any charset
of the code pages (else UTF-8), and walks multipart parts to depth `MaxDepth` 10 and at most `MaxParts` 100; a
`message/rfc822` part is an attachment `<subject>.eml`, a broken base64 part is skipped. `MailHtmlText.ToText(html)`
is a linear HTML-to-text pass (scripts, styles, `head`, `iframe`, `svg` and the like dropped with their content, no
URL kept, entities decoded, at most one empty line in a row); the HTML is never shown. `MailNote` builds the note
from `MailContent` alone: `TitleFor(content, fallbackDay, zone)` is `<yyyy-MM-dd> <subject>` (the day the mail was
sent in local time, else today; the subject cleaned with `MeetingNote.Clean`, `No subject` when empty),
`Numbered(title, n)` adds ` <n>` for a clash, `Mentions` gives the sender, To and Cc once each (at most
`MaxMentions` 50; a name with `@`, or one `PersonParser.NormalizeTyped` refuses, is no name), and
`Format(title, content, mentions, kept, notKept, zone)` writes `# <title>`, then `- From:` (`@[Name]` or
`(no name)`), `- To:`, `- Cc:` (`and N more` past the cap), `- Date: yyyy-MM-dd HH:mm`, `- Subject:`,
`- Attachments:` and `- Not kept:`, each header one line, cleaned with `SafeText.Clean` and made inert, then the body
in a `text` fence longer than any backtick run in it, cut at 1,000,000 characters with `The body was cut.` after the
fence. Every mail address in the text becomes `(address)`.
`DesktopActions.ImportMail(dropped)` refuses a drop that is not exactly one file (`Drop one .eml file on its own.
Nothing was imported.`), a file over 10 MB (`That mail is over 10 MB. Nothing was imported.`), bytes that are no mail
(`Can't read that mail. Nothing was imported.`) and a sensitive top-level `mail` note (`The mail note is sensitive.
Nothing was imported.`, no key asked for), each writing nothing. Otherwise it creates the missing `mail` note
(`# mail\n`), the child `mail/<title>` (numbered 2..99 on a clash), stores at most `MaxKept` 20 attachments in
`mail/.attachments/` through `NoteAttachments.Add` (an address in a file name's stem becomes `(address)` first; the rest, and every unsupported type, listed under `- Not kept:`),
saves the text and creates the missing people pages the way `OpenPerson` does (an existing page or alias is reused; a
sensitive `people` note leaves the mentions and makes no page). The dropped bytes are only read. In `Main.razor`
`AttachDropped` sends any drop that holds an `.eml` to `ImportMail` and every other drop to `AttachFiles` as before;
on Done the new note opens (the open note, sensitive or not, is not changed) and the status bar shows accent
`Created a note from the mail.`, a refusal is grey. Tests: `EmlParserTests`, `MailHtmlTextTests`, `MailNoteTests`,
`MailImportActionsTests`, `MainTests.DropEml*`.

## Screenshots into the inbox

**Screenshots into the inbox** (job 260): Core `ScreenshotInbox.Add(store, attachments, fileName, bytes, now)`
(size, then `CleanName` + `Sniff` must give a PNG/JPEG/GIF/WebP whose extension matches, then a sensitive inbox is
refused by name, a missing inbox is created as `# inbox\n`, `NoteAttachments.Add` stores the image, and
`Inbox.Capture` appends `- yyyy-MM-dd HH:mm Screenshot ![<name>](.attachments/<name>)`; when the capture fails the
stored file is deleted again, never through a link). `ScreenshotInbox.HotkeyName(now)` is
`screenshot-yyyyMMdd-HHmmss.png`. Settings: `"screenshots":{"folder":<absolute path>}` through
`SettingsStore.ReadScreenshotFolder` (null when missing, a broken shape throws) / `SaveScreenshotFolder` (invalid
shape: `ArgumentException`) / `RemoveScreenshotFolder` (false and no write when not set), every other key kept.
`DesktopActions.CaptureScreenshot()` (sensitive inbox refused before the area picker, cancel writes and shows
nothing), `ImportScreenshot(path, lastTry)` (only a direct, non-dot, non-link image child of the saved folder;
others are Refused/`Missing` and quiet; the source stays; `Locked`/`Unreadable`/`Busy` show only on the last try),
`SetScreenshotFolder` (absolute, at most 1024, existing, outside the Context folder; each refusal its own text) and
`ClearScreenshotFolder`; every result goes to the notifier as `Screenshot added to inbox.` or
`Screenshot not saved: <reason>.` `ScreenshotFolderWatcher` (one non-recursive `FileSystemWatcher`, Created and
Renamed, 300 ms debounce, one file at a time, each path once, 1 + `MaxRetries` 5 tries with the `RetryDelay` hook,
`Processed` for tests) follows `DesktopState.Changed`, so saving or removing the folder restarts or stops it; a
missing folder is never created. `ScreenshotHotkey` runs one capture per press (a press during a capture is
ignored). The real parts are macOS only and picked in `Program.cs`: `MacScreenCapture` (`/usr/sbin/screencapture
-i -x <root>/.tmp/screenshot-<guid>.png`, no shell, the temp file removed) and `MacGlobalHotkey` (Carbon
`RegisterEventHotKey`, Control+Option+Shift+S); other systems get neither. Settings `h3` `Screenshots` (after
Pasting): the hotkey line (`DesktopState.IsMac`, injected by `DesktopFixture.IsMac`), the folder status (grey
`Folder: <path>`, red `Folder not found.`, red `Can't read the screenshot folder setting.`), `input.screenshot-folder-field`,
`Save folder`, `Remove folder`. Tests: `ScreenshotInboxTests`, `ScreenshotActionsTests`,
`ScreenshotFolderWatcherTests` (events from a fake watch, bounded `SpinWait` on `Processed`, job 570), with
`FakeScreenCapture` and `FakeGlobalHotkey`.

## Command bar

**Command bar** (job 282, macOS only): a second global hotkey, Control+Option+Space (`GlobalHotkeys`: key codes,
modifiers and the ids 1 screenshot / 2 bar; `MacGlobalHotkey(keyCode, modifiers, id)` answers only events whose
`GetEventParameter` id is its own), opens `PhotinoCommandBarWindow` (a chromeless, topmost 640x300 child window
serving only `wwwroot/commandbar/commandbar.{html,js,css}` through its `ctxbar:` scheme; CSP `'self'`; the page sets
text only through `textContent`). `CommandBarHotkey` shows the bar when none is open and focuses it otherwise.
Each bar gets a `CommandBarHost`: JSON messages `complete`/`run`/`close` (over 4 KiB, malformed or unknown: no
answer), answers `suggestions`/`result`/`close`/`focus`; one run at a time; an `ok` result closes after
`CloseDelay` (1.5 s, through the injected `delay`). `CommandBarRouter` (pure, reads no file): `Route` sends `todo`/`note`/`capture`
(first word, any case) to Context; any other line runs nothing and shows `Type todo, note or capture.` (job 632);
`Suggest` ranks only those three command names with `CommandMatcher`.
Context lines go through `CommandBarContext` (a singleton) to `Main.RunFromBar`, which Main registers in
`OnInitialized` and unregisters on dispose (the one Actions caller not bound to an event attribute, allowed by
`ActionCallProblems`); `todo` uses `TodoCommand.TryParse` (shared with the palette's `/todo`), `note` calls
`DesktopActions.NoteToday` (`- HH:mm <text>` at the end of today's daily note, 1-1000 chars, 3 retries, sensitive
refused). Settings `h3` `Command bar` (after Screenshots): the hotkey line. Tests: `CommandBarRouterTests`,
`CommandBarHostTests`, `CommandBarHotkeyTests`, `CommandBarMainTests`, `NoteTodayActionsTests`.

## Crash log

**Crash log** (job 237, `CrashLog.cs`, desktop only): `CrashLog(root, utcNow, version, os, home)` writes into
`<root>/.logs/` (a dot folder, so `List()` and `DataWatcher` ignore it). `Write(source, e)` writes
`crash-yyyyMMdd-HHmmss-fff.log` (UTC; `-2`..`-99` on a clash, `FileMode.CreateNew`) holding only the UTC time, the
version, the OS, the source and per exception (depth first, `InnerException` and every
`AggregateException.InnerExceptions` entry, at most `MaxDepth` 10 levels) the full type name, the message and the
stack trace, each through `SafeText.Clean`, the home folder replaced by `~` (ignoring case) and cut to `MaxText`
(2000; only the home folder becomes `~`, other absolute paths in messages and stacks stay); never `Data`, environment, arguments or a machine/user field; below `MaxBytes` (64 KiB, later entries left
out). It then keeps the newest `MaxLogs` (10) regular files named exactly like a log (no link; `File.Delete`, its only
writing call besides `File.WriteAllText` and the `CreateNew` stream) and returns the path, or `null`; it never throws.
The session file `.logs/session` holds `running <ISO-8601 UTC start>`, `running <start> <code>` or `clean <start>`
(written in place). **Exit reason** (job 334, `ExitReason.cs`): `RecordExit(ExitReason)` rewrites it as
`running <start> <code>` (codes `process-exit`, `logoff`, `shutdown`, `close-app`; `ExitReasons.Code`/`Text`/
`FromCode`); only the first reason counts, nothing is written before `Begin()` (a second copy) or after `End()`
(a normal exit raises `ProcessExit` after it), `End()` after it still writes `clean <start>`; the decision and every
session write happen under `gate`; it never throws. `ExitReasons.FromEndSession(ending, flags)` maps `WM_ENDSESSION`
(`ending` false: null; `ENDSESSION_LOGOFF` 0x80000000: `Logoff`; else `ENDSESSION_CLOSEAPP` 0x1: `CloseApp`; else
`Shutdown`; `ENDSESSION_CRITICAL` ignored).
`Begin()` reads it (missing, unreadable, over 200 bytes or malformed, including `clean <S> <code>` and four or more
words: no session, no hint; a third word that is none of the four codes is no reason), returns a
`CrashHint(LogPath, Folder)` for the newest log whose name time is at or after the previous start, or after a
`running` session with none writes an `unclean-exit` log (`CrashLog.UncleanText(start, reason?)`: with a reason
`No exception was caught. The app recorded how it ended: <text>. Previous start: <S>.`, the texts `the .NET runtime
shut down (Environment.Exit or a normal process exit)`, `Windows was logging off`, `Windows was shutting down or
restarting (also for updates)`, `Windows asked the app to close (an installer or update)`; without one `No exception
was caught and no exit reason was recorded; the process was killed or ended without warning. Previous start: <S>.`)
and returns that; then writes `running <now>`, where now is read after that
write and is at least 1 ms after the newest log's name time (so a shown log never shows again on the next start).
`End()` writes `clean <start>`. Nothing is written through a link: when `.logs` is a link, a reparse point or not a
folder (`CrashLog.IsPlainFolder`), or `session` is a link, a folder or a reparse point, the write is skipped.
**Regular files only** (job 920): `session` is read (`ReadSession`) and rewritten (`PrivateFile.Rewrite`) only
through Core's `RegularFile.Open`, which off Windows opens with libc `open` and `O_NOFOLLOW | O_NONBLOCK | O_NOCTTY |
O_CLOEXEC` (no `O_TRUNC`), checks on the open descriptor (`fstat` on macOS, `statx` on Linux) that it is a regular
file, and only then takes .NET's share lock (`flock`, exclusive for `FileShare.None`), so a held file still fails as
before; like .NET's handle, its stream lifts that lock (`flock(LOCK_UN)`) after the last flush and before the close,
so a copy of the descriptor in a forked child never keeps it held; on Windows it opens through .NET and refuses a reparse point, a folder, a device or a stream that can't seek.
Anything else (a FIFO, a device node, a socket, a link) throws `NotRegularFileException` (an `IOException`,
`Can't use <path>: it is not a regular file.`) at once, never blocking: a FIFO or device as `session` reads as no
session (no hint) and every session write is skipped silently, so `Begin`, `RecordExit` and `End` return as usual.
The same type check, without a lock, is `RegularFile.IsRegularPath` (job 939): off Windows `Open in default editor`
opens the note read-only with those flags, checks the type on the descriptor and closes it, so an empty note is
launched while a FIFO, device, socket, folder or link is refused without blocking.
`Program.cs` builds it right after `VelopackApp.Build().Run()` (`NoteStore.DefaultFolder()`, OS description +
architecture, `StartupUpdate.CurrentVersion`, the user profile), hooks `AppDomain.UnhandledException` (`unhandled`)
and `TaskScheduler.UnobservedTaskException` (`unobserved-task`, then `SetObserved()`) and `AppDomain.ProcessExit`
(`RecordExit(ExitReason.ProcessExit)`; job 334), calls `Begin()` only through
`DesktopStartup.Begin` once it holds `<root>/.desktop/running.lock` (job 315: a second copy never reads or writes
`session`; job 920: `PrivateFile.OpenLock` opens `running.lock` through `RegularFile.Open`, and a link, FIFO or
device in its place (`NotRegularFileException`, caught before `IOException`) is no other copy: `Begin` goes on
without a lock and calls `CrashLog.Begin()`, with no hand-over and no show request, and
`DesktopRequest.IsLockFree` is true; job 518: on Windows `Begin` also takes `WindowsFrontWindow.AllowForeground`, the hook that lets the
running copy in `primary.pid` take the foreground, see [Second copy](tags.md)), on Windows after the hand-over return starts `SessionEndWatcher` (job 334, user32 P/Invoke, no
package: a background thread with a hidden top-level window of its own class and a `GetMessage` loop;
`WM_QUERYENDSESSION` answers TRUE and records nothing, `WM_ENDSESSION` records `FromEndSession`'s reason before it
returns; never throws, a failed start leaves the app without it; no test loads it), registers the
log and the hint (when there is one) as singletons, and calls `End()` after `app.Run()`. `App.razor` wraps `<Main />`
in `CrashBoundary` (`ErrorBoundaryBase`; `OnErrorAsync` writes source `component`; shows red `p.crash-boundary`
`Something went wrong. Crash log: <path>. Close and reopen Context.`). `Main` renders `CrashHintBar` first: with a
hint `.crash-hint` (fixed at the top, theme colours) reads `Context closed unexpectedly last time. Crash log: <path>`
(path in `title`) with `Open folder` (`DesktopActions.OpenCrashFolder(hint)`, the launcher with `CrashHint.Folder`,
only when it is a plain folder at click time; otherwise, or on a throw, red `Can't open the folder.`) and `Dismiss`. Both components get the optional services through
`IServiceProvider.GetService`. `CrashLog.cs` names no `NoteStore`, `DesktopActions` or `Console.` (`DesktopSourceTests`).
Not covered: a web-view render crash while the app keeps running (only the next start's `unclean-exit` sees it);
WebView2 `ProcessFailed` (Photino exposes no `CoreWebView2`); restart versus shutdown; macOS logout (SIGTERM shows as
`process-exit`). Manual check on Windows: sign out or restart with the app open, then the next log names it;
after `taskkill /F` it says no reason was recorded.

## Update

**Update:** `Program.Main` starts with `RunningCopies.Enter(Environment.ProcessPath)` and
`VelopackApp.Build().SetAutoApplyOnStartup(copies.AloneAtStart && MacAppBundle.CanReplaceRunning()).Run()` (Velopack's
install/update hooks; `CanReplaceRunning` is always `true` off macOS), and before the window opens
`StartupUpdate(IUpdateSource).Start()` runs the silent update on a pool thread: it returns at once and never throws. Not
`IsInstalled`: nothing is called. Installed but not `CanReplace` (macOS only, job 1066): no check either, outcome
`CannotReplace`. Otherwise `CheckAsync`; when a newer version is found, `DownloadAsync` once. The updater itself is
started only by `StartupUpdate.Closing()` (job 1066), through `ApplyOnExit` (put in place after the app has ended, no
restart), because it waits 60 s and then replaces an app that is still open. `Program.cs` calls `Closing` as the last
line of `Main`, after `crashLog.End()` and `data?.Dispose()`, so the session is already marked clean when the updater
starts; on macOS `app.Run()` never returns, so `MacAppQuit.OnQuit` calls `crashLog.End()` and then `Closing` from
AppKit's `NSApplicationWillTerminateNotification`, and `MacAppQuit.EndWithin(20)` (`alarm(2)`) ends a quit that hangs.
Only the first `Closing` counts, it never throws, a failure is one more `failed:` line, and it starts nothing without a
finished download, when `CanReplace` is no longer true or when `isLastCopy` (`RunningCopies.Leave`) says another copy is
open. A build not put in place then (also after a kill or a crash) is a pending package: `VelopackApp.Build().Run()`
applies it at the next start and restarts into it. `RunningCopies` keeps a named `Mutex` (a hash of the executable's
path, this user, never owned) open in every copy; a copy that made it new is alone. Any exception or
cancellation is swallowed with no output on screen; the next start tries again. Job 396: each run ends in one
`UpdateOutcome(Utc, Version, Kind, NewVersion, Error)` (`UpdateResultKind` `NotInstalled`, `CannotReplace`, `NoNewer`,
`Downloaded` (`IUpdateSource.FoundVersion`), `Failed`; `Text` `not installed`,
`can't replace itself here, move Context to Applications`, `no newer version`, `downloaded <v>, applies on exit`,
`failed: <type>: <message>`, the message one line, cut to `MaxMessage` 200, no stack trace, through
`UpdateOutcome.OneLine`: CR/LF/tab to spaces, `SafeText.Clean`, a URL's query and fragment dropped).
`StartupUpdate(source, UpdateStatus, record, utcNow, isLastCopy)` sets `UpdateStatus.CanReplace`, then
`UpdateStatus.Installed` (`bool?`, null until read or when `IsInstalled` threw), calls `record` (a throw swallowed) and
then sets `UpdateStatus.Last`; `UpdateStatus` (thread-safe, a singleton service `Program.cs` registers) raises
`Changed`, a throwing listener ignored. `UpdateLog(root, utcNow, home)`.`Write` (the `record` Program passes, never
throws) appends `yyyy-MM-ddTHH:mm:ssZ <ShownVersion> <Text>` (home folder as `~`, line cut to 1000) to
`<root>/.logs/update.log`: folder through `PrivateFile.CreateFolder` and `CrashLog.IsPlainFolder`, a linked or non-file
`update.log` left alone, existing lines read as strict UTF-8 (oversized or unreadable: start over), the newest
`MaxLines` 100 kept and the oldest dropped until under `CrashLog.MaxBytes`, written through
`PrivateFile.Rewrite`/`OpenNew`; the crash log's rotation never touches it. Job 920: the existing lines are read
through `RegularFile.Open` (`Open`, `Read`, share `Read`, size cap kept) and `Rewrite` opens through it too, so a FIFO
or device node as `update.log` reads as empty and its write is skipped, without blocking the update check. Job 945
(#221): `NotifyLog(root, utcNow)`.`Write(line)` (the reminder notifier's log, at most one line per app run) appends
`yyyy-MM-ddTHH:mm:ssZ <line>` (one line through `UpdateOutcome.OneLine`, cut to `UpdateLog.MaxLineLength`) to
`<root>/.logs/notify.log` by the same rules as `update.log` (`PrivateFile`, `0600`/`0700` off Windows, no link, no
folder in its place, read through `RegularFile.Open` with `UpdateLog.Existing`/`Bytes`), never throws and names no
process. `StartupUpdate.ShownVersion(v)` drops `+<commit>` (blank: `development build`). Velopack may keep its own log
under `%LOCALAPPDATA%\ContextDesktop` or in `~/Library/Logs/velopack_<package id>.log` (`Context-<rid>` or
`Context-stable-<rid>`); Context never relies on it.
`StartupUpdate.IncludePrereleases(version)` is true only for a SemVer version with a prerelease label
(`StartupUpdate.CurrentVersion` is the assembly's informational version). `VelopackUpdateSource` is the one real
source: Velopack's `UpdateManager` over `GithubSource` with the fixed repository URL for a develop build, or for a proper
release, on Windows and on macOS, over `SimpleWebSource` with that URL's `/releases/latest/download/` (jobs 1099 and
1121, why is in [release.md](release.md), *Where a copy looks*); no access token (so it can never list a draft
release), no explicit channel and no downgrade. Installed means
on Windows installed by `Setup.exe` and not the portable copy, on macOS a `Context.app` that holds the updater's files
(develop builds and releases; a `dotnet run` or a test has none). `MacAppBundle.CanReplace(path)` is true only when the running
program is `Contents/MacOS/<file>` of a `.app` bundle that this user can replace without administrator rights (the
bundle and its folder are writable, by `access(2)`; it creates nothing), so an app that macOS runs from a read-only
place or a disk image never starts the updater. A build with `-p:ContextTestUpdateFeed=<folder>` reads a local folder
instead of GitHub ([release.md](release.md), macOS updates). The only update UI is the read-only *Version* section last
in `SettingsPanel` (after *Context Pro*): `h3#version-heading`, `p.app-version` `Version <ShownVersion>`,
`p.update-mode` (grey `Checking for updates…` before the first outcome,
`Couldn't tell whether this copy updates itself.`, `This copy doesn't update itself (not installed by Setup.exe).` or
on macOS `This copy doesn't update itself.`, `Move Context to the Applications folder so that it can update itself.`
when it can't be replaced where it is, else `Updates itself from the develop|stable channel.`; grey
`Update status unknown.` without an `UpdateStatus` service) and `p.update-last` (`role="status"`, grey
`No update check yet.` or `Last check <yyyy-MM-dd HH:mm in State.Zone>: <Text>`, red when failed); it re-renders on
`UpdateStatus.Changed` and has no button and no dialog. `wwwroot/index.html` (CSP meta tag,
`img-src 'self' blob: data:` (`blob:` for attachment images, `data:` for Mermaid diagrams, job 912), `frame-src 'self'`
for the Mermaid frame (job 263), only `journal.js`, `keys.js` (job 948), `pagemenu.js` (job 1130), `editor/editor.js`,
`titlebar/titlebar.js` and `_framework/blazor.webview.js`, in that order), `wwwroot/app.css` and
`wwwroot/editor/editor.css`.
