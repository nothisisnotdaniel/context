# Desktop: pages, sidebar, top bar and triage

Read this before you change a desktop page (settings, review, board, people, todos, tags and links), import, export or share, the sidebar or top bar, quick capture, inbox triage, waiting-for todos or 1:1 topics.

## Pages

**Pages (job 193):** `Main` holds one `page` (none, triage, people, tags, settings, appointment, board, search, todos; job 1005 added on this day, see [docs/on-this-day.md](on-this-day.md)); opening one replaces another. The note area
(`div.note-area`: breadcrumb to `LinksPanel`, or with no note open only the grey `p.no-note` `No note open. Click
Today to open today's note.`, job 216) gets `hidden` while a page shows, but stays mounted so
unsaved editor text survives. In a split view a page covers only its own pane's note (job 1144,
[split-view.md](split-view.md)). Each page's root has class `page` and an icon-only `button.close` (aria-label and title
`Close`) last in `.panel-bar`; `TagPanel` keeps its text `Close`.
Header (job 697): the page title (`.editor-bar .note-title, .panel-bar h2`) is 24px, bold, `letter-spacing: -0.02em`
in `--accent-strong`, inside the unchanged 44px bar. A daily note (a top-level `yyyy-MM-dd` name), a meeting note
(`DesktopState.MeetingNoteDay`) and the appointment page show their day as `p.page-subtitle` (`MonthGrid.DayLabel`,
13px `--grey`, from the name or the `DateOnly` only) as the next sibling of the bar; it scrolls with the page, and no
other page or note has one. The bar's buttons (`.panel-bar > button`, `.format-bar button`) are pills
(`border-radius: 999px`, `nowrap`, `flex: none`) grouped at the right (the first one has `margin-left: auto`); the icon
`.page .close` keeps its 32px rounded square.

## Settings

**Settings:** `SettingsPanel` (the `Settings` button in `NotesPanel`, or `/settings`; `Main`'s `page`;
a page in place of the note area; the × (job 193), opening a note or `Today` hides it) has these sections (the *Repository folders* one is job 280's, see Work items), all
reloaded after every `State.Changed`. **Appearance** (job 341, the first section): `h3#appearance-heading` `Appearance`, then
`div.theme-choice` (`role="group"`, `aria-labelledby` the heading) with `button.theme-system`/`-light`/`-dark`/`-cream`
(`System`, `Light`, `Dark`, `Cream` (job 575), in a flex row; exactly the saved one `aria-pressed="true"`, filled with `--accent-strong` and `--on-accent`; all disabled while busy; grey `Loading…` in
`p.theme-state` until `DesktopState.ThemeSetting()` (never throws, `System` on error) has loaded) and
the status bar. Clicking a button that isn't pressed runs `DesktopActions.SetTheme(AppTheme)`
(Core `SettingsStore.ReadTheme`/`SaveTheme`, exactly `"appearance":{"theme":"system"|"light"|"dark"|"cream"}`, anything else
reads as `System`, a broken file throws only when it can't be read or isn't an object; the save replaces
`appearance`, keeps the rest, re-checks `dayEnd` and `savedSearches`, 64 KiB limit; `SettingsStore.ThemeName` gives
the fixed lower-case names): Done gives accent `Theme: System.`/`Theme: Light.`/`Theme: Dark.`/`Theme: Cream.`
(`DesktopActions.ThemeText`) and raises `OnThemeChanged`, Refused or Failed red `SettingsNotSavedText` with the
pressed state kept. `Main` (which injects its own `EditorInterop` as `ThemeInterop`) calls
`EditorInterop.SetThemeAsync(ThemeSetting())` (`ContextEditor.setTheme` with the fixed name) on its first render and
on each `OnThemeChanged`. `DesktopFixture` plans `ContextEditor.setTheme` for every test, records the calls
(`Themes()`) and releases `ThemeSet` once per call; `ThemeActionsTests` covers the action, the state read and
`Main`'s first call. **Custom themes** (job 579, files in `docs/storage.md`): after the four buttons, one
`button.theme-custom` (`data-slug`, name cleaned to one line, cut with an ellipsis, `title` the full name) per theme
of `DesktopState.ThemeList()`; the pressed one follows `DesktopState.ChosenTheme()` (`ResolvedTheme`: the stored
`ThemeChoice`, the `Shown` one, which is System while the chosen custom file is missing, and the base and colours).
Clicking runs `DesktopActions.SetTheme(ThemeChoice)` (custom: `"custom:<slug>"`, Done `Theme: <name>.`, a theme whose
file is gone Refused `That theme no longer exists.`). **Presets** (job 580, `ThemePresets.All`, Dim Cream): one
`button.theme-preset` (`data-slug`) each right after Cream and before the custom themes; clicking stores
`"preset:<slug>"` (Done `Theme: Dim Cream.`, an unknown preset Refused as a missing theme) and `Main` applies its base
and colours like a custom theme's; presets have no `li.theme-row`. `ul.theme-list` has one `li.theme-row` per theme
with `span.theme-name`, `Edit`, `Rename` (an `input.theme-rename-field` with `Save name`/Enter and `Cancel`;
`RenameTheme`, the slug stays, Done `Renamed theme to <name>.`) and `Delete` (a `ConfirmDialog` `Delete the theme
<name>? Its file is removed.`; `DeleteTheme(slug, Confirmation)` removes only the file, Done `Deleted theme <name>.`;
a deleted chosen theme leaves the window on System and `settings.json` unchanged). `New theme…` opens
`div.theme-new-form`: `Start from` buttons (`base-theme-system`/`-light`/`-dark`/`-cream` and `base-theme-custom` per
theme, System pressed first; job 580: `base-theme-preset` per preset after Cream, copying its base and colours),
`input.theme-name-field` and `Edit colours` (a name not 1 to 60 characters gives
red `A theme name must be 1 to 60 characters.`) and `Cancel`; nothing is written yet. The editor `div.theme-editor`
(`h4` `Theme: <name>`, `Based on <base>.`) has one labelled `input type="color"` (`.theme-colour-field`,
`data-key`) per `ThemeColours.Keys` and, for a Cream base, the card set (`.theme-card-colour-field`, labels
`Cards: …`; job 583 adds `Sidebar text`, `Todo text`, `Red (errors)` and `Yellow (warnings)`; changing Text also
moves the Sidebar text and Todo text pickers of the same set until the user changes one, which then keeps its own
value). The colour input CSS rules are scoped under `.settings-panel` (job 613). Each change shows at once
through `OnThemePreview` (`ThemePreview`) and `Main` calls
`EditorInterop.SetThemeAsync(base, colours, cardColours)`, which sends `ContextEditor.setTheme(name, {colours,
cardColours})` with only the checked overrides (the plain one-argument call when there are none); `theme.js`
builds a constructed stylesheet from the sixteen known keys and `#rrggbb` values only (`themeCss`), adopted after
`app.css` with the theme's own selectors (Cream: also the card and the top-bar/collapsed-rail blocks), and drops it
for a built-in theme. `p.theme-contrast` lines warn of pairs below 4.5:1 (`ThemeColours.ContrastWarnings`;
job 583 adds sidebar text, todo text, red and yellow pairs; job 564: each line has a left border in `--yellow`;
job 612: the text is in `--text`, so a weak yellow never hides it, and a `--yellow` warning sign comes before it;
Save still works). `Save` runs `CreateTheme` (new, then chosen) or `SaveTheme` (existing; only the keys that differ
from the base are written); `Cancel` writes nothing and `OnThemeChanged` puts the saved theme back. While previewing
`Main` ignores state changes; leaving Settings re-applies the saved theme. **Sidebars** (job 490, no Settings section): `SidebarLayout(LeftWidth, LeftCollapsed,
RightWidth, RightCollapsed)` (Core `SidebarLayout.cs`, with `SidebarSide`; `Default` 240/open, 280/open; bounds
left 160-480, right 200-520, `Step` 16; `WithWidth` clamps, `EdgeMoved(side, delta)` widens the left and narrows the
right as the edge moves right) is stored as `"sidebars":{"left":{"width":N,"collapsed":B},"right":{…}}`
(`SettingsStore.ReadSidebars`: missing file or property gives `Default`, a side whose width isn't an integer in bounds
or whose `collapsed` isn't a boolean is that side's default, throws only for an unreadable or non-object file;
`SaveSidebars` throws `ArgumentOutOfRangeException` for a width out of bounds before reading, else like
`SaveTheme`). `DesktopState.SidebarSetting()` never throws (`Default`); `DesktopActions.SetSidebars(layout)` (no
refresh) is Done with an empty text, else Refused/Failed with `SidebarsNotSavedText` `Can't save the sidebar layout.`,
which `Main` shows red in the status bar (the layout stays for the session; the next Done clears only that message).
`Main` reads it on its first render (after the theme) and calls `EditorInterop.SetSidebarsAsync(left, right)`
(`ContextEditor.setSidebars`, `editor/src/sidebars.js`: sets `--left-width`/`--right-width` in px on the root
element only for integers in bounds). **Narrow window** (job 836): after the first render `Main` calls
`EditorInterop.WatchWidthAsync` (`ContextEditor.watchWidth`, `sidebars.js`: reports `Math.round(innerWidth)` once and
then at most once per animation frame after a `resize`, only when it changed, through `[JSInvokable]
OnViewportWidth`, which raises `ViewportWidthChanged` only for 1 to 100000). `SidebarLayout.Shown(width)` (Core) is
the layout shown: the right side collapses below `56 + left + 6 + MainMin (360) + 6 + right + 8` (956 at the default
widths, or with the left collapsed), then the left side below `56 + left + 6 + 360 + NarrowRail (32) + 8` (702);
widening brings them back, a side saved collapsed stays collapsed, and a width of 0 or less changes nothing. This
never saves: the toggles, `aria-expanded`, the resizers and the hidden panels follow the shown layout; a toggle on a
side only the narrow view collapses opens it for the view (no save) until the width crosses that side's threshold,
while a toggle on a side saved collapsed saves it open as before. While the window is narrower than
`SidebarLayout.NarrowTopBarBelow` (956, the default layout's width with both sides open), whatever the saved layout,
or the view collapses a side (`SidebarLayout.NarrowAt`), `.layout` gets `narrow`: `app.css`'s `.layout.narrow`
rules let the top bar grow (`grid-template-columns: auto minmax(min-content, 1fr) auto`, height auto), hide the search pill's text and key and wrap `.top-bar-buttons`, so Capture and its popover stay
in the window; the layout at 1084 px is unchanged. **Sidebar folds** (job 696): `NotesPanel`'s folded sections (Core
`SidebarSection` `SavedSearches`/`Pinned`/`Recent`, stored ids `saved-searches`/`pinned`/`recent` through
`SidebarSections`) are stored as `"sidebarFolds":["pinned",…]` (`SettingsStore.ReadSidebarFolds`: a missing file or
key, or a value that isn't an array, folds nothing; unknown, non-string and repeated ids are skipped; throws only for
an unreadable or non-object file. `SaveSidebarFolds(folded)` writes the ids in sidebar order, keeps every other
property, else like `SaveSidebars`). `DesktopState.SidebarFolds()` never throws (none folded);
`DesktopActions.SetSidebarFolds(folded)` (no refresh) is Done with an empty text, else Refused/Failed with
`SidebarFoldsNotSavedText` `Can't save the sidebar sections.`, which `NotesPanel` shows red in the status bar (the fold
stays on screen; the next Done clears that line). `.layout` has six fixed columns (job 608: `56px var(--left-width,240px) 6px
minmax(0,1fr) 6px var(--right-width,280px)`, each region placed by its class: `.activity-strip`, `.notes-region`,
`.left-resizer`, `.current-region`, `.right-resizer`, `.todos-region`) and the classes `left-collapsed` (the
panel's column and its separator's are 0, only the strip stays), `right-collapsed` (a 32px rail, that separator not
rendered, its column 0) and `resizing` (no text selection). Job 577: the layout is the frame
(`--frame`, 8px padding on its top and right), the left sidebar lies flat on it, and the main and right regions are
rounded cards with the frame between them (a collapsed right rail stays flat; see the theme paragraph in
[desktop-editor.md](desktop-editor.md)). The icon-only `button.sidebar-toggle.left-toggle` (its icon is the Context logo as one inline SVG with fixed
colours, open and collapsed alike; job 642; since job 687 the app icon's tilted book with the same eight paths in the same order and the icon's `rotate(-10 512 512)`: the `#FFFFFF` `.book-ring` (so it shows on dark frames), the `#111111` `.book-outer` edge, the white `.book-page` block, the `#222222` `.book-cover` and `.book-spine`, two `.book-lines` page lines and the pink `.book-mark` ribbon;
no `id`, `<defs>`, `var(` or `currentColor`) is the first button of the icon strip (see [Sidebar icon strip](#sidebar-icon-strip)), `button.sidebar-toggle.right-toggle` sits in the
right aside's `div.sidebar-head` (both `Collapse/Expand left/right sidebar` as `aria-label` and `title`,
`aria-expanded`, `aria-controls`). Each aside (`#left-sidebar`, `#right-sidebar`) holds `div.sidebar-panels`,
`hidden` while collapsed (the panels stay mounted). The left sidebar's grey (job 707,
`--sidebar-grey` on `.notes-region`, `color-mix(in srgb, var(--text) 20%, var(--grey))`) is the `--grey` of its
panels (`.notes-region > .sidebar-panels`), so its headings, row icons and grey lines move toward `--text`: in every
built-in theme and preset they keep at least 4.5:1 and the plain grey's contrast on the frame. Job 718 (story #721)
removed job 707's book pattern; `.notes-region` has `overflow-x: hidden` and `overflow-y: auto`, so the left sidebar
never scrolls sideways and shows a vertical scroll bar only when its content is longer than the panel
(`SidebarGreyTests`). Between the regions,
`div.sidebar-resizer.left-resizer`/`.right-resizer` (`role="separator"`, `aria-orientation="vertical"`, `Resize
left/right sidebar`, `tabindex="0"`, `aria-valuenow/min/max`): a primary pointerdown starts a drag, `.layout`'s
pointermove/up/cancel are bound only while dragging; a move sets the width from the drag's start and calls
`setSidebars` without a render (`Main` implements `IHandleEvent`: an event that sets `quietEvent` is not rendered),
a move with no button pressed ends the drag (a release outside the window), the release saves once when the layout
changed. Keys on a separator: ArrowRight/ArrowLeft move the edge by `Step`, Home/End the bounds, Enter collapses and
focuses the toggle; each change saves once (a change made while a save runs is saved right after it). `DesktopFixture`
plans `ContextEditor.setSidebars`, records the calls (`Sidebars()`) and releases `SidebarsSet` once per call;
`SidebarActionsTests` (action, state read) and `SidebarLayoutUiTests` (through `Main`) cover the desktop,
`SidebarLayoutTests` and `SettingsStoreTests` the Core. *Exchange calendar* shows `DesktopState.CalendarLinkSetting()`
(`CalendarLinkView.Show`: grey `No calendar link set.`, the masked link with the last download in the calendar's
zone, or red `Can't read calendar-link.txt. …`), one `<input type="password">` (no `value`, no `@bind`,
`autocomplete="new-password"` so the web view offers no saved password, `maxlength`
`DesktopActions.MaxCalendarLinkLength` = 2048; rebuilt with a new `@key` after a save, a refused or failed save
and a cancelled Replace, so the typed link leaves the DOM, and the component's `typed` copy is cleared then, on
`Close` and in `OnDisposing`, when `Main` drops the panel without `Close`), `Save link` / Enter
(`DesktopActions.SetCalendarLink(value, Confirmation?)`: length and `CalendarLink.Validate` first, so `off` is
Refused and never removes the link; with a link stored or unreadable and no confirmation it is Refused
`NotConfirmed` and the panel asks in a `ConfirmDialog`; while it is open the field and `Remove link` are disabled
and Enter does nothing) and `Remove link` (`DesktopActions.RemoveCalendarLink(Confirmation)`); both go through
`CalendarLinkView.Run`, delete the cached calendar copy and answer with fixed texts and the mask only. The refused
and failed save texts (`CalendarLinkInvalidText`, `CalendarLinkNotSavedText`) end with `Type the link again.`, and
after either the next render moves the focus back to the empty field (`LinkFieldReference`). *Meeting notes* (job 1070, after *On this
day*) shows a grey hint and `Check headings` (`button.meeting-headings-check`); only that button reads notes.
`DesktopActions.PreviewMeetingHeadings` counts, and a `ConfirmDialog` asks `Change the heading of <n> meeting notes to
title and date?` (plus `Links in <m> notes are updated too.`), or the section says `No meeting note headings to
change.`. `Change` calls `ChangeMeetingHeadings(names, Confirmation)`; `p.meeting-headings-result` shows the result and
one red `p.meeting-headings-skipped` line names each skipped note. Before the check and again before the change
`Main.HeadingsHeld` saves the unsaved text of both panes (a failed save: red `Save <name> first.`, nothing changed);
afterwards `Main.HeadingsChanged` reads each open, clean plain note again. See **Old headings** in
[desktop-editing.md](desktop-editing.md). *Graphs* (job 666,
after *Repository folders*, see [graphs.md](graphs.md)) shows grey `Loading…` in `p.graph-state` until `DesktopState.GraphList()` has loaded (red
`Can't read graphs.json.` when it can't be read), then `ul.graph-list` with one `li.graph-row` per graph (`default`
first): `span.graph-name`, `span.graph-folder.cut` (cut by CSS, full path in `title`), `open` (`span.graph-open`) on the
open graph, `saved` (`span.graph-saved`) on the saved one when it is open too, else `opens next time` (the same span)
with `Close Context` (`button.graph-close`, job 1175), `Switch and close` (`button.graph-switch`) on every graph that is
neither open nor saved, and `Remove` (`button.graph-remove`) only on a registered graph of those. Below it,
`input.graph-name-field` (text, `maxlength` 32), `Choose folder…` (`button.graph-choose`, `IFileDialog.OpenFolder`; the
chosen folder shows in grey `p.graph-chosen`) and `Add graph` / Enter (`DesktopActions.RegisterGraph`; without a chosen
folder red `Choose the graph's folder first.`), then the grey hint `p.graph-hint` `A graph's folder must be your own,
and no one else may open it (on macOS and Linux: chmod 700).`. Each result is a status line (accent when done, red with the fixed
refusal text otherwise); a done add empties the field and the chosen folder. `Remove` calls `UnregisterGraph` (`Removed
graph <name>. Its folder was not touched.`). `Switch and close` calls `SwitchGraph` (`Context opens graph <name> next
time.`) and then `CloseGuard.Close()`, which saves unsaved edits first. `Close Context` calls only
`CloseGuard.Close()`: the choice is saved already. *Backup* (job 1079, after *Graphs*) writes the open graph as one ZIP
into a chosen folder, and `Restore from backup` (job 1088) unpacks one into a new graph, which then shows in
*Graphs*; see [backup.md](backup.md). *Sensitive notes* shows `DesktopState.SensitiveKey()`
(`SensitiveKeyView`: `Unsupported`, `NotSetUp`, `Unreadable` or `Shown` with `KeyDetails`): rows `Name`,
`Thumbprint` (whole, selectable) and `Expires` (`yyyy-MM-dd` in UTC or `Does not expire`); it never calls
`Agree` and creates no key. Both reads run off the UI thread and never throw.

## Review

**Review:** `ReviewPanel` (`/review`, argument ignored; `Main`'s `reviewShown`, at the top of the main region
under the top bar) draws `DesktopState.Review()` (off the UI thread, never throws: on an error an empty view
with `TodosUnreadable` and `DoneLogUnreadable`): heading `Week review`, `Close`, the grey range, then `Changed notes` (date and a
`note-button` through `RequestOpen`), `Done todos` (job 293: the done-log entries, date and text), `Overdue` (`overdue` dates), `Next week` (an `h4` per day with
appointments: time, title, location), the grey empty texts (`No notes changed.`, `No todos done.`,
`Nothing overdue.`, `No appointments next week.`), red `Can't read the done log.` in Done todos, red `Can't read todos.json.` in Overdue and the
calendar texts (as `DayAppointmentsPanel`'s feed line). It reloads on `State.Changed` keeping the shown rows;
`Close`, opening a note or `Today` hides it.

## Board

**Board (job 242):** `BoardPanel` (`section.page.board-panel`, `/board <tag>` or `TagPanel`'s `button.board-open`;
`Main`'s `page`, `Page.Board`, `boardShown`; a bad argument is red `Type /board <tag>.` in the status line) has the
heading `Board #tag` and the icon-only ×, and shows `DesktopState.Board(tag)` (`BoardPage`: settings read, then
`BoardView.Build` under the index lock): one `section.board-column` per column (`aria-label` and `h3` its name, `No
status` for cards without a token) with a `ul` of `li.board-card[draggable=true]`: the note's name as a
`button.note-button` (`RequestOpen`), a todo card's text in `span.board-todo`, and `button.board-move` ← / →
(`Move to <col>`, the columns on either side; a No status card only to the first). (Job 673: the card shows the normal
pointer on hover and `cursor: grabbing` while pressed, children included; no open hand.) A drop on another column or a
move button calls `DesktopActions.MoveBoardCard` (`BoardView.Move`): Done reloads; Changed, Missing, Failed and
Busy show their red line in the status bar. Grey `No board for #tag. Add it under "boards" in settings.json.`,
red `Can't read settings.json.`, red `Can't read the board.`, grey `No notes or todos have #tag.`. It reloads on
`State.Changed`, keeping the shown cards.

## People

**People (job 239):** `PeoplePanel` (`section.page.people-panel`, the person icon `button.people-open` in `NotesPanel`'s
bar between Triage and Tags, `OnPeople`; `Main`'s `page`, `Page.People`) lists the person pages (`People.PersonOf`)
of `Snapshot.Notes` only (no index, no file read), sorted by `Title` ignoring case, then ordinal, in
`ul.people-list` (`aria-label="People"`): one `button.person-open.cut` per page, text `DesktopText.NoteName(Title)`,
`title` through `OneLine`, opening it through `RequestOpen` (job 338: person pages are flat: never in the recent list,
no grey parent in the pinned list, no Subpages section, no `New subpage`/`Move`); none: grey `p[role=status]` `No people yet. Mention
someone as @[Name] and open the mention to add their page.`. Sensitive notes are not listed. Job 694: a row whose
title has a `People.SurnameFirst` name holds, inside its button after the name, a grey `span.surname-target`
`→ <name>` with `title` `Mentions now go to <name>`. Its × closes it.

## Filters

**Filters** (job 291, Core `PeopleAttributes.cs`): `PeopleAttributes.Build(index, store)` (`Found`,
`IndexUnreadable`) syncs and reads `AttributeValues("affiliation"/"role")` of the direct person pages only: `People`
(note name -> `PersonAttributes`: shown `Affiliations`/`Roles` distinct by `ValueKey`, stored order, `HasAffiliation`/
`HasRole(key)`) and the options `Affiliations`/`Roles` (`AttributeOption(Key, Label)`, distinct by `ValueKey`, label
from the first page in ordinal name order, sorted by label ignoring case, then ordinal); `Shown(value)` turns exactly
one `[[X]]` into the trimmed `X`. `DesktopState.PeopleAttributes()` runs it under `indexGate`, never throws. The panel
renders by name from the snapshot until it loads; then `select.people-affiliation`/`select.people-role`
(`aria-label`, first option `All` = `""`, values = keys, text through `OneLine`; a filter with no values is not
rendered) above the list, `button.people-clear` `Clear filters` while one is set, grey `No people match these
filters.` in place of the list, and per row a grey `span.person-details` in the button (roles `, ` joined, ` · `,
affiliations, through `OneLine`). A bad index: everyone, no filters, red `Can't read the attributes.`. Reloads on
`State.Changed` keeping the rows; a selection that is gone resets to `All`; older results are dropped.

## Todos page

**Todos page (job 331):** `AllTodosPanel` (`section.page.all-todos-panel`, `aria-label` `Todos`; the checkbox
icon (a rounded `rect` and a tick `polyline`, job 488) `button.todos-open` in `NotesPanel`'s bar between Tags and
Decisions, `OnTodos`; `Main`'s `Page.Todos` through
`OpenPage`) lists every open global todo from the snapshot only (`NoteTodos.Merge(Todos, NoteTodos)`: `todos.json`
todos, tied ones included, and `- GLATER`/`- GNOW` note lines; never `- LATER`/`- NOW`/`- [>]`, job 602), in that order split into `section`s with an
`h3` and `ul.all-todos-list`: `Overdue`, `Today`, `Upcoming`, `No due date` (only groups with rows; waiting-for todos
in their date group). Rows are built like `TodoPanel`'s (checkbox, `span.date` class, time, repeat, text with mention
buttons to `OnPerson`); a note todo has `button.todo-note` (`OnOpen`, Main's `RequestOpen`), a tied todo
`button.todo-meeting` (`OnMeeting((Title, Day))`, Main's `OpenAppointment`) plus grey `Meeting cancelled or moved` for
an id in `MeetingHints`. Ticking works as in `TodoPanel`, with the same status-bar texts and Undo; grey
`No open todos. Add one in the todo list or type - GLATER in a note.` only when both lists are empty and readable,
red `Can't read todos.json` / `Can't read the note todos.` otherwise. The sidebar `TodoPanel` stays as it is.
Job 590: the rows are two lines as in `TodoPanel` (docs/desktop.md): the text, then the grey `span.todo-meta` with
`Overdue`, date, time, repeat, `button.todo-meeting` and hint or `button.todo-note`. The group `h3`s, a meeting's
`Todos` and the sidebar's `Waiting for` share one small grey label rule. Job 1089: a click on a row's text or Enter on
its checkbox opens the todo's details (docs/desktop.md).

## Tags and links

**Tags and links:** `TagsPanel` (the `Tags` button in `NotesPanel`, or `/tags` without an argument; `Main`'s
`page`) lists `DesktopState.Tags()` (`TagsView.Build`): one button per tag with its grey note count; job 295: when `TagsView.Skipped` (filled for `AllTags` only) is not empty, a grey `p.tags-skipped` `Not indexed (over 5 MB): <a>, <b>.` follows (names through `DesktopText.OneLine`, at most `MaxSkippedNames` (10), then `, … <k> more`), in the empty-tags state too; the command line `tags` output is unchanged; a click
shows `TagPanel` for it below the list (`aria-pressed` on that button); its × hides both, `TagPanel`'s only
itself, and opening a note or `Today` hides both. `/tags <tag>` opens `TagPanel` directly. `LinksPanel`
sits under `NoteEditor` and lists `DesktopState.Links(name)` (`LinksView.Build`): per `NoteLink` the name (a button
through `RequestOpen`; a missing target is grey text), the link text (see Note links) and the shared tags as buttons
(`TagPanel`); grey `<name> has no linked notes.`, red `Can't read the links.`, and for a sensitive note only grey
`Sensitive notes have no links.` with no lookup. Both read only (no `Actions.`), run under `indexGate`, never
throw, and reload in `StateComponent.OnStateChangedAsync` (called after every `State.Changed`) keeping the shown
rows meanwhile; a result for another note or an older request is dropped. Job 936: a reload for the shown note
that gives `NoSuchNote` while rows are shown (the note was renamed or moved away) keeps those rows, and so does the
`Name` change that follows, until the new name's result arrives; while the shown view is no finished result for the
current `Name` the panel shows `Loading…`, never the empty line, and opening a different note still clears to
`Loading…`. Each panel's last child is a visually hidden `p.visually-hidden.row-count` (`role=status`,
`aria-live=polite`), always rendered and holding the count only while rows are shown (`1 tag` / `<n> tags`,
`1 linked note` / `<n> linked notes`, invariant digits), empty otherwise. `TagPanel`'s heading `Notes with #tag` is
`h2.cut` with the shown tag in `title`, so a long tag ends in an ellipsis inside the pane while `Board` and `Close`
keep their size (`.panel-bar h2` `min-width: 0`, the bar's buttons `flex: none`).
`PersonPanel` (job 156) sits above `LinksPanel` on a person page (`People.PersonOf(name)`) and lists
`DesktopState.Person(name)` (`PersonView.Build`): `Mentioned in` note buttons (through `RequestOpen`) and
`Appointments` (date, time text, one-line title and location), then (job 159) `Open todos` and `Done todos`, between them (job 487)
`Todos in notes` (`ul.person-todos.note-todos`, `li.person-todo.note-todo`: date only when dated, text with
`button.mention` calling `OnPerson` → `Main.OpenMention`, `button.todo-note` opening the note, no checkbox); in
`Waiting for`, `Open todos` and `Todos in notes` a row dated before `Snapshot.Today` shows `span.overdue-label`
`Overdue` (the todo list's word and `--accent-strong`) before its date, `Done todos` never (job 1073); grey
`No notes, appointments or todos mention <name>.`, red `Can't read the mentions.`, red `Can't read the todos.`; above all rows (once loaded, in every state) one red `p.alias-clash` (`role="status"`) line per
`PersonView.AliasClashes` entry; it follows the same read-only, `indexGate`, reload and stale-result rules. A
mention chip calls `OnPerson`; `Main` (asking first when dirty) calls `DesktopActions.OpenPerson` and opens the
result, or shows its red refusal.
Job 694: on a plain page titled `Surname, Firstname` (`People.SurnameFirst(Person)` non-null; no offer when `Main`'s
`Sensitive` is true), `PersonPanel` shows above everything an accent `p.surname-move.cut` `Mentions of @[<title>] now go
to <name>.` (full text in `title`) and one button: `button.surname-rename` `Rename to <name>`, or, when another person
page of `Snapshot.Notes` has that name ignoring case (`People.PersonOf`, `PersonParser.Key`), `button.surname-merge`
`Merge into <that page's title>`. A click asks `Main`'s `Guard` (`MergeHeld`: red `Save <page> first.` in the status
bar when the open page is dirty, no dialog), then opens a `ConfirmDialog`: `DesktopActions.RenameQuestion(page,
people/<name>, LinkUpdateCount)` with `Rename`, or `MergeQuestion(page, target, MergeLinkCount)` with `Merge`. Confirm
calls `RenameNote(page, <name>)` or `MergeNotes(target, page)` (links updated, history kept as for any rename or
merge); the result shows in the status bar (accent when done, red for a refusal or links left; the dialog closes and
the page stays). Job 947: the rename question keeps the names from `LinkUpdateNotes` and passes them as `shown`; on
Refused/`LinksChanged` the red `LinksChangedText` shows in the status bar and the question is asked again as a new
dialog (focus on Cancel) with `RenameQuestion(page, people/<name>, <new count>)`, without calling `OnMoved`, as often
as the links change; the merge question is unchanged. A done move calls `OnMoved` → `Main.Merged`, which opens the target (and, as after any merge of
the open note, shows the similar notes). Mentions in note text are never rewritten; there is no bulk migration and
no CLI command.
`FindPanel` (job 157, `/find <attribute> <value>`: split at the first space, `NormalizeKey`, value collapsed;
a bad one shows red `Type /find <attribute> <value>.`) sits after `TagPanel` with the heading `<key>:: <value>`
and a Close button, and lists `DesktopState.Find(key, value)` as note buttons (through `OnOpen`); grey
`Loading…`, grey `No notes have <key>:: <value>.`, red `Can't read the attributes.` (red usage line for an `InvalidQuery`); same read-only,
`indexGate`, reload and stale-result rules. Opening a note closes it.
`SearchPanel` (job 170, `/search <text>`, the top bar's Search popover (job 218) and saved searches through
`Main.ShowSearch(text)`, which bumps `searchRequest` so the same text starts over; job 285: `Main`'s `Page.Search` with `searchShown`, a page in place of the note area, so the
outline is not rendered; another page, Esc or the icon × closes it) has the heading `Search: <text>` (`Search` when blank) and the icon-only × (`Close`), then `input[type=text].search-input`
(job 207; `aria-label="Search"`, placeholder `Search notes`, maxlength 200, focused on every request; Return searches
the typed text, Esc closes). A tag filter (`TagFilter.IsTagFilter`) lists `DesktopState.TagFilter(text)` (under
`indexGate`, never throws) as `note-button`s with no line: grey `No notes match <filter>.`, red `Type a tag filter
like #project and not #done, or #1234 and #work for a work item.` for `Invalid`, red `Search text can be at most 200
characters.` for `TooLong`. Other text lists `DesktopState.Search(text)` (`SearchView.Build` under `indexGate`, never
throws): per hit (job 285) an `li` with `div.hit-head` (the `note-button`, text `DesktopText.NoteName`, full name in `title`;
grey `span.type`, `Types` joined by `, ` through `OneLine`, only with types; grey `span.date`, `Modified` as
`yyyy-MM-dd` in `State.Zone`) and the grey `span.line` (cut by CSS, full text in `title`): `SearchPanel.SnippetOf`
splits the raw line at `MatchStart` into before, `<mark>` (the matched characters) and after, each through
`OneLine`; more than `MaxBefore` (40) characters before it become `…` and the last 40, the cut moved past a
surrogate pair; tag-filter rows stay name-only; at most `MaxRows` (100), then grey `… <n> more` (both kinds). Job 295: with hits (both kinds) a grey `p.search-count` with `role="status"` comes before `ul.search-hits` (`aria-label="Search results"`): `1 note found` / `<n> notes found`, `n` the full count; none for blank, errors or no matches. Grey `Loading…`, grey `No notes contain
<text>.`, red `Can't read the search index.`, grey
`Type text or a tag filter like #project and not #done, or #1234 and #work for a work item.` for blank (nothing
read), red `Type at least 3 characters to search.` and `Search text can be at most 200 characters.`. When results
show (`Found`/`NoMatches` of either kind) `button.search-save` `Save search` opens `input.search-save-name`
(`aria-label`/placeholder `Search name`, maxlength 50, focused): Return calls
`Actions.SaveSearch(name, trimmed query)` (its only action), Esc hides it; the result goes to the status bar (accent
on Done, else red). Reload and stale-result rules as the other panels. Opening a note or `Today` closes it.
Job 379: a text whose trim is `#<n>` or (job 1019) `AB#<n>` (`SearchPanel.IsWorkItemQuery`) goes to
`State.Search(text, from, to)` before the `TagFilter.IsTagFilter` check (`#project` and mixed filters such as
`#1234 and #work` stay tag filters); the `<mark>` is `#<n>` for both forms. After the input, `div.search-dates` holds
`input[type=date].search-from`/`.search-to` (`aria-label` `From`/`To`); a change searches the shown text again (not
the typed one), a cleared box removes that bound, a new request clears both; saved searches keep only the query, and
`Save search` is offered for `#<n>`, `AB#<n>` and mixed filters too (job 1019). Red `The start date is after the end
date.` for `InvalidRange`. Only notes are listed (job 632), with the usual count
line. The roving tab stop covers the note results.
Keyboard (job 285): the result buttons are a roving tab stop (`tabindex` 0 on one, `-1` on the rest; ArrowDown in
the input focuses the first, ArrowDown/ArrowUp move and stop at the last, ArrowUp on the first goes back to the
input; Enter opens, and the click the browser sends after it is ignored until keyup). Job 948: the status lines,
result lists and `… N more` lines sit in one always-rendered `div.search-results` (no CSS; the input, the date boxes
and the save bar stay outside it), and on the first render `EditorInterop.PreventKeys` (`wwwroot/keys.js`) prevents
the browser default (page scrolling) for ArrowUp and ArrowDown on it only; Tab, Enter and typing keep theirs, and
the release on dispose ignores every error. `OnOpen` carries `(Note,
Text)`, the shown query; `Main.OpenFromSearch` opens the note through `RequestOpen` (save or discard flow) and
then shows `button.search-back` (`Back to search`) above the breadcrumb; it shows the page again for that text
with `Focus` = the note (that row, else the first, is the tab stop and gets the focus). Since job 1150 that is a Back
step when the entry before the note is that search. It goes when another note, Today, a day or any page opens, the
Search page included.
`DecisionsPanel` (job 180, job 343, `/decisions [tag]`, or with no tag the exclamation-mark icon `button.decisions-open`
in `NotesPanel`'s bar between Todos and Settings, `OnDecisions`, job 488; both go through `Main.ShowDecisions`;
job 804: a page of its own, `Page.Decisions` with the tag in `Main`'s `decisionsShown`, `section.page.decisions-panel`
in place of its pane's note, which is `hidden` while it shows; both sidebars stay as they are) has the
heading `Decisions` (with a tag `Decisions: #tag`) and the icon-only `Close` x of every page (`aria-label` and `title`
`Close`), and lists `DesktopState.Decisions(tag)`
(`DecisionsView.Build` under `indexGate`, never throws) in two sections, the tag filtering both:
`section.open-questions` (job 1110, `h3` `Open questions`, `ul.question-rows`) above `section.decided` (`h3`
`Decisions`, `ul.decision-rows`). A question's row is a decision's with `Question <label>`, then `ul.question-options`
with each option's text and its `Pros` and `Cons` (`.points-name`, a word, not only a colour), and grey `p.options-more`
`More in the note.` when the limits of `DecisionOptions` left something out. Without questions one grey `p.no-questions`
(no `role`) says `No open questions.` or `No open questions in notes tagged #<tag>.` Per decision a grey `span.date`,
`span.decision-number` (a button `Decision 1234`, or `Decision ab12-1234` for another prefix or a clash alias, that
opens the note at the decision through `OnOpenDecision`, or grey `unnumbered`), a
`note-button` with the note's title (`MeetingNote.ShownTitle`, through `NoteName`; full name in `title`; opens at the
top through `OnOpen`), grey `span.people` (only with people), `span.text` with the headline in a button (jumps like the
number; an unnumbered row opens the note at the top) and `button.decision-expand` (`aria-expanded`, `Show full
text` / `Hide full text`) that shows `p.decision-full` (each line through `OneLine`, `white-space: pre-wrap`); job
349: `button.decision-copy` (`Copy`, `aria-label` `Copy reference to Decision <label>`) copies `#!d<label>` through
`copyToClipboard` and shows grey `Copied #!d<label>.` (red `Can't copy …` when refused), and a decision with copies
has grey `span.decision-places` `Also in: <notes>`; at
most `MaxRows` (100) per section, then grey `… <n> more`. Grey `Loading…`, grey `No decisions yet.` / `No decisions in
notes tagged #<tag>.`, red `Can't read the decisions.`, red `Type /decisions [tag].` for an invalid tag (nothing read);
same read-only (its one `Actions.` call is `SendQuestion`, job 1136), reload and stale-result rules.
Opening a note, `Today` or another page closes it; a new start always begins with it closed (nothing of it is saved).
Asked again while shown it only changes the tag. `Close` is a Back step (job 1150, *Back and Forward* below), so Forward
reaches the view again; with no earlier entry no note is open afterwards (`No note open.`), or the note under it shows.
`Main`'s `RequestOpen(name, heading, decision)` keeps `pendingDecision` through the unsaved-changes dialog and gives
the new editor `Decision` (the open note itself jumps through `JumpToDecisionAsync`).
`DecisionPanel` (job 1125, `Page.Decide` with the label in `Main`'s `questionShown`) is the page of one open question.
The label and the headline of a numbered question on the Decisions page open it (`OnOpenQuestion`,
`Main.ShowQuestion`); an unnumbered question still opens its note. Unsaved text is saved first (`HeadingsHeld`), and
when that fails the page doesn't open and the red line shows. `Close` and a decision (`BackToDecisions`) go back to the
Decisions page with its tag, as a Back step when that is the entry before, and `Show in note` opens the note at the
question. The screen itself is Verdict's `DecisionScreen` from the package `Verdict.DecisionUi` (record 750; its
`decision.css` is linked before `app.css`, which sets every colour token of it on `.decision-screen` from Context's
theme variables and lets the question and the option titles wrap, which the package cuts to one line, with the choice
circle at the first line); Context copies none of it.
The host passes every note text through `OneLine` first, since the package cleans more weakly; an option's `Id` is its
position, and what is written comes from the note's raw text. The page reads the question with
`DesktopState.OpenQuestion` (never throws; `QuestionView`): grey `Loading…`, `This question is no longer open.` or red
`Can't read this question.`, both with what was typed still shown. It reloads on every state change: the choice and the
typed texts stay while the question and its options are the same (whole texts, also past the length shown), else the new
ones show, the choice goes and a line says so. `Decide`, `No longer needed` and `Add option` go through
`DesktopActions.DecideQuestion` and `AddQuestionOption`, which write only when the note still has the bytes the page
read, keep the previous ones as a history version and say in red on the page why nothing was written (what is written:
[tags.md](tags.md), Open questions). After a decision `Main` shows the Decisions page with `Question <label> is
decided.`; after every write a pane that shows the note, without unsaved text, reads it again. Job 1136: this page and
the row of a numbered question on the Decisions page have `Send to Verdict` and show how the question stands there; while
Verdict has it, it can't be decided here ([verdict.md](verdict.md)). Job 1138: `VerdictOffers` is the section `From
Verdict` with the decisions that came back, on the Decisions page above the open questions and on this page below the
question (only its own). It is there only when there is something to show; `Bring into note…` asks first with the exact
paragraph, and after the write `OnWritten` or `OnDecided` runs as after a decision made here. Its refusal stays on this
page, with `This question is no longer open.`, when the question is gone.
`SimilarPanel` (job 268, `/similar`; `Main`'s `similarShown`, after `DecisionsPanel`) has the heading `Similar notes`
and `Close`, and lists `DesktopState.Similar()` (under `indexGate`, never throws): per pair two `note-button`s
(`OnOpen`), the grey `span.reason` (`same title`, `similar title`, `<n>% same text` rounded down, joined by `, `) and
`button.keep-first`/`keep-second` `Keep <name>`; at most `MaxRows` (100), then grey `… <n> more`; grey `Loading…`,
grey `No similar notes.`, red `Can't read the notes index.`. Above the rows, one grey `p.capped` line (no `role`) per
`SimilarNotesView.Capped` entry (job 963): `<Count> notes share the title <Title>; only 50 are compared.` (numbers
invariant, the title through `DesktopText.OneLine` and default encoding, so markup in it shows as text). A Keep button asks `Main.MergeHeld` (either note open
and dirty: red `Save <name> first.`), then `DesktopState.MergeLinkCount` (`LinkRenamePlan.ForMerge`, read-only) and
the `ConfirmDialog` `Merge <source> into <target>? Its text is added to <target>, links in <n> notes are updated and
<source> stays in its history.` (`Merge`); confirm calls `DesktopActions.MergeNotes(target, source, confirmation)`:
refusals (no confirmation, `Missing`, same note, sensitive `Locked` with no key call, subpages, attachments in another
folder, over `MaxEditBytes`, a failed link round trip) write nothing; else the source's bytes are kept through
`HistoryStore.Keep`, the target is saved as its text without trailing line breaks + `\n\n` + the source's text (BOM
dropped, its own links rewritten) through `SaveIfUnchanged(..., HistoryStore)`, the source removed with `Delete(...,
removeHistory: false, removeAttachments: false)` and other notes' links rewritten as on rename (`LinksLeft` text
`Merged <s> into <t>, but links in <k> notes couldn't be updated: ...`). After the save the source is read and kept
again (an edit made during the merge gets a version). The source then stays on disk and nothing after it runs (no
delete, no link rewrite, no recent, pinned, outline or collapsed cleanup; the target is never rolled back) in three
cases, each Failed `SourceKept` with `Name` the target and a text that ends with `<t> already contains the merged
text; you can remove <s> by hand.`: the read or keep fails (job 615, `Merged <s> into <t>, but can't keep the history
of <s>, so <s> was not removed.`), its bytes differ from the version read at merge start (job 956, `<s> changed during
the merge, so it was not removed.`), or it has a subpage now (job 956, `<s> got a subpage during the merge, so it was
not removed.`; the small gap between this re-check and the delete is accepted). The hash compare runs first, so a
source both edited and given a subpage gets the changed text. The result goes to the status bar (accent on
Done); `Main.Merged` opens the target when the source was open and reloads an open clean target. A merged note is
recovered by creating a note with its name and opening History.

## Import and export

**Import and export:** the only paths the desktop reads or writes outside the data folder come from the OS
dialog (`IFileDialog.OpenMarkdownFiles()`: several `*.md`, empty when cancelled or failed;
`SaveExportFile(suggestedName)`: `null` when cancelled, adds `.md` to a name without extension; Photino's save
dialog takes no file name, so `PhotinoFileDialog` shows the suggestion in the dialog title), never from typed
text, and both actions still re-check everything. `DesktopActions.ImportNote(path, Confirmation?)` (not fully
qualified: `Can't read <path>.`; `NoteStore.Contains`: `That file is already in the Context folder. Nothing
changed.`; `<ValidateTitle text> Rename the file and import it again.`; `<name> is sensitive. Nothing was
imported.`; a name without `.md`: `Can't import a file that isn't .md: <path>` (Invalid, before any read);
`NoteStore.ReadImport`: `No such file: <path>`, `Can't import a file over 5 MB: <path>`, `Can't import an empty
or special file: <path>` (Invalid; job 927: also a source whose last part is a symbolic link, as the read opens
no-follow), `Can't read <path>.`; job 602: `Can't import a file over 5 MB with its todos as
global todos: <path>` (Invalid) when the global-todo rewrite grows the file past 5 MB; without a confirmation the save is create-only, so an
existing plain note, also one that appears after the checks (`NoteTakenException`), is Refused `NotConfirmed`
with the note's name as text; with one, `NoteStore.Save` replaces; then `Imported|Replaced <name>. The source is unchanged; delete it if you don't need the
plain copy: <path>`) and `ExportNote(name, path)` (`Export to a path outside the Context folder. Nothing was
written.`; `<name> no longer exists. Nothing was done.`; `<name> is sensitive. Make it plain to export it.`
without any `Agree`; an existing file or directory: `That file already exists; choose a new name: <path>`;
`Can't read <name>.`; `NoteStore.WritePlainCopy` with `FileMode.CreateNew`: `Exported <name> to <path>` or `Can't
write <path>.`; no refresh). Only the replace question carries `NotConfirmed`, no answer holds an exception message, and
every path and name shown goes through `DesktopText.OneLine`. Job 1181: a file that declares a daily template is
imported as `templates/<title>` (`NoteTemplates.Save`), refused with the second-template text when the graph has
one, and with `templates is sensitive, so its templates can't be used.` when `templates` is sensitive.
`NotesPanel` has `Import` (or `/import`, which
`Main` passes to `NotesPanel.Import()`; a typed argument is ignored): at most 100 files (`Choose at most 100
files.`), one line per file in the chosen order in a `role="status"` region that is always in the page (a cancelled picker
clears the previous lines, job 385) (accent Done, red otherwise, cut by
CSS with the full text in `title`); files that would replace a note are written only after one `ConfirmDialog`
(`Replace <name>?` or `Replace <n> notes? <names>`, confirm label `Replace`), and Cancel or Esc leaves grey `Not
replaced: <name>`. The More actions menu of a plain note has `Export` (or `/export`; argument ignored; no note open: red
`Open a note first.`; a sensitive note has no item and `/export` shows the sensitive text without a dialog):
a dirty editor is refused with `Save <name> first.`, else `SaveExportFile("<name>.md")` and `ExportNote`'s text
in the main status line.

**Import images (job 597):** after the save, `ImportImages.Find(content)` (Core, pure) finds each inline image
`![alt](dest)`, `![alt](dest "title")` and `![alt](<dest>)` outside fenced code (```` ``` ````, `~~~`) and code
spans whose destination has no URL scheme (two or more characters and `:`, so `C:\`/`C:/` is a path); the
destination is unescaped and percent-decoded as UTF-8 (kept as written when that fails). Reference-style images,
HTML `<img>` and Obsidian `![[x]]` are left alone. Alt and title are at most 1000 bytes, a destination 4096, and the
bytes looked at stay within 16 x the file's length + 1 MB (past it the rest is left as written), so a crafted file
is scanned in linear time. `ImportImages.ResolvePath` resolves each destination against the source's folder (a fully
qualified path as is; `..` resolved) with string work only, then keeps it only by an allow-list (`IsAllowedPath`):
a local path (Windows `C:\…`/`C:/…`; elsewhere one leading `/`, not under `/net` or `/Network` in any case, also below
`/System/Volumes/Data/`, where macOS autofs mounts the named host), or a file on the same share or autofs host as the
source itself. UNC, `//host`, `\\?\`, `\\.\`, `\??\` and every other form (beyond that same share) are never
touched. Distinct full paths are tried in order, at most `MaxLinkedNames` (100). A file is
read only when its name has an image extension (`png`, `jpg`, `jpeg`, `gif`, `webp`). Job 927: its path first goes
through `NoteStore.ResolveImportImagePath(full, folder)`, which walks it from the root and resolves every folder link
on it. It finds a link only by reading it (`FileSystemInfo.LinkTarget`, never `Exists`, `Attributes` or another call
that follows a link), and a link's target, taken relative to the link's folder and made full, has to pass
`IsAllowedPath` against the source's folder as written before the walk touches it; so a local link onto `/net/<host>`
or another share never reaches it. After 40 links, for a target that is not allowed or when a read fails it gives
`null`, and the image is skipped unread (it still counts in `<m>`). The last part is never resolved. The resolved
path is read through `NoteStore.ReadImportImage` (the `ReadImport` rules with the 10 MB `NoteAttachments.MaxBytes`:
a file link on the last part is found first by reading it only (`LinkTarget`, never a call that stats its target)
and refused; missing, a directory, length 0 (empty, FIFO, device) never opened, larger refused; opened through
`RegularFile.Open`, no-follow with the handle checked, so a file swapped for anything but a regular file after the
checks is refused; a file another process holds under an exclusive lock can't be read, as before) and only when
`Sniff` gives an image; then `NoteAttachments.Add` stores it (`CleanName`, clash `-2`..).
One import (one `ImportNote` call) reads at most `NoteStore.MaxImportTotalBytes` (200 MiB) of images, in order
(`ImportBudget`): a file whose length would take the total over it is skipped without being read, later files that
fit are still copied, and a file that is read counts in full even when `Sniff` or `Add` then rejects it. `ImportImages.Rewrite` replaces only those
destinations with `.attachments/<stored name>` (brackets dropped, title and every other byte kept) and
`NoteStore.Save` writes the note again (no `.history` version). The line then ends in ` Copied <n> of <m> images.`
(`m` = distinct local destinations; nothing is added when there are none), followed by ` Over 200 MB in total, not
copied: <leaf>, <leaf>.` when images were skipped over the total (their leaf names in order; their destinations stay
as written). When an `Add` or the second save throws,
the images stored by this import are deleted, the note keeps the source's bytes and the line ends in ` Couldn't copy
its images.` (still Done). `ImageSources` also lists a source followed by a space (a title), so titled images show.

## LogSeq import

**LogSeq import (job 662):** `NotesPanel` has `Import LogSeq graph` (`type="button"`, next to `Import`): the folder
comes only from `IFileDialog.OpenFolder()` (Photino `ShowOpenFolder`; `null` when cancelled or failed, which shows
nothing and clears the previous lines). `DesktopActions.PreviewLogseqImport(path)` runs `LogseqImport.Scan` (Core,
reads only, never refreshes); refusals are one red line in the import status region: `That folder is no LogSeq
graph (no pages or journals folder).` (not fully qualified, or neither `pages/` nor `journals/` is a real folder;
a link does not count), `Choose a graph outside the Context folder.` (the graph inside the root or the root inside
the graph), `That graph has more than 5000 pages; Context imports at most 5000.` (more than 5000 top-level files of
`pages/` and `journals/` together). Otherwise `LogseqImportDialog` wraps `ConfirmDialog` (`Import the notes, daily
notes and assets of the LogSeq graph <folder>?`, confirm label `Import`) around a scrolled preview (a focusable
region with a visible focus outline): `<n> notes, <d> daily notes, <a> assets` (accent),
each note to create, the clashes in red (`Already in Context: <name>`, any case, sensitive notes too; `Same name as
<file>: <name>` for a later page whose name an earlier one in ordinal file order already took), and the skipped
files in grey (`Not a journal date`, `Not a Markdown page`, `Not a regular file`, `Not a valid note name: <file>
(<ValidateTitle text>)`, `Not UTF-8 text`, `Over 5 MB`, `Its parent is a sensitive note`, `Can't read <file>.`, job
1181: the second-template text then `Skipped: <file>` for a `templates/` page that would be a second daily template).
Cancel or Esc writes nothing. Every line goes through `DesktopText.OneLine`.

Scan rules: only top-level files of `pages/` and `journals/` (no subfolders, dot files ignored, links and special
files skipped). A page name is the first leading `title::` value, else the file stem (`.md` in any case) with `___`
and `%2F` read as `/` and `%XX` decoded as UTF-8 (kept as written when that fails); each `/` segment is
`NormalizeTitle`d and `ValidateTitle`d, and the full name is at most 400 characters. A journal named
`yyyy_MM_dd.md` (ASCII digits, a real date) becomes the top-level daily note `yyyy-MM-dd`. A file is read through
the `ReadImport` rules (5 MB; a BOM dropped; strict UTF-8; an empty file is an empty note); the note text is
`# <leaf>\n` plus the file text with `TodoNotation.ToGlobal` applied, so LogSeq `TODO`/`LATER`/`DOING`/`NOW`/`DONE`
blocks become global todos, `key:: value` lines stay at column 0 as attributes, and everything else (links, tags,
block refs, queries, line endings) is kept byte for byte; a text over `MaxEditBytes` is `Over 5 MB`. Namespaces
become subpages: a missing ancestor is planned as a heading-only note (counted in `<n>`), or from its own graph page,
and an existing plain note is reused as the parent; a sensitive one skips its children. The plan keeps only names
and paths, never page text.

`DesktopActions.ImportLogseqGraph(plan, Confirmation)` (only from the dialog; without it Refused `NotConfirmed`)
calls `LogseqImport.ImportGraph`, which re-reads each file and is create-only (`CreateWithText` at the top level,
`CreateChild` below): a note that appeared after the preview is never touched and shows `Not imported, already
exists: <name>`. Assets are `![..](dest)` and `[..](dest)` links (`ImportImages.Find(content, links: true)`, outside
code) whose destination, resolved against the page's folder with string work, lies inside `<graph>/assets/`, with
every folder segment a real folder (no link), a regular file of 1 byte to 10 MB whose extension `Sniff` knows;
`NoteAttachments.Add` stores it after `ReadImportImage` and `Sniff`, and the destination becomes
`.attachments/<stored name>` (`ReadForEdit` + `SaveIfUnchanged`). Job 927: the read opens no-follow and checks the
handle (`RegularFile.Open`), so an asset swapped for a link after the scan is refused and keeps its link. One
`ImportGraph` call reads at most `NoteStore.MaxImportTotalBytes` (200 MiB) of assets in total, in order over its
pages: an asset whose length would go over it is not read, its link stays as written, the report has one red line
`Over 200 MB in total: <assets/…>` (its path relative to the graph with `/`) per skipped file and note, `<a>` does not
count it, and the asset step is no failure; later assets that fit are still stored. The preview is unchanged (counts
only). A failed asset step deletes that note's stored
files and leaves its text as written (`Imported without its assets: <name>`). The answer is one accent line
`Imported <n> notes and <d> daily notes, copied <a> of <m> assets. The graph folder is unchanged: <folder>` and a red
line per failure (`Not imported, can't read its file: <name>`, `Not imported, can't save: <name>`); the state
refreshes once. The graph folder is only read: names, bytes and times stay as they were.

## Share

**Share (job 250):** `NoteHtml.Render(title, text, resolveImage, leaveOutPrivate)` (Core, pure, reads no file)
makes one self-contained page: `<!DOCTYPE html>`, `<meta charset="utf-8">`, the CSP meta `default-src 'none';
img-src data:; style-src 'unsafe-inline'`, the encoded `<title>`, one inline `<style>`, no script. It renders
headings h1-h6, paragraphs, `-`/`*`/`1.` lists nested by indentation (tasks as ☐/☑), `>` quotes, fenced code as
`<pre><code>`, code spans, `**strong**`, `*em*`/`_em_` (in list items too); a list item whose text starts with `> `
(`- > quote`, job 594) holds `<blockquote><p>…</p></blockquote>` with the inline pass applied; everything else (tables too) is a paragraph, and all text is
encoded. Tags show as `TagParser.Format`, `[[Note]]`/`[[Note#Heading]]` as the target and `@[Name]` as the name,
never as links (inside code as written); the backslash the editor added before a lone
backtick is hidden as in the editor (job 1122, `AddedBackslashes.Find` on the whole note, before private lines go);
`[text](url)` is an `<a href>` only for http/https/mailto (any case),
else just the text, and a mailto href is `MailtoLink.Clean(url)` (job 918: only the `to`, `cc`, `bcc`, `subject` and
`body` fields stay, no `#`; see the web links in desktop-features), http(s) hrefs as written;
`![alt](src)` is a `data:` image only among `NoteAttachments.ImageSources` (the 20-image cap)
and when `resolveImage` gives an image, else `[image: alt]`. With `leaveOutPrivate` every line on which
`TagParser.LineHasTag(line, "private")` (outside fences) is left out. Job 910: the embedded images of one page
total at most `NoteHtml.MaxTotalImageBytes` (25 MiB of raw bytes, about 34 MB of base64). Images are checked in
render order and every embedded occurrence counts (a repeated source is resolved once but counted each time); an
image that would push the total over the cap shows `[image: alt]` and is counted, and a later image that still fits
is embedded. `Render` returns a `SharedPage` (`Html`, `LeftOut`; `ToString()` gives only `SharedPage`), and
`LeftOut` counts only these: images past the 20-image cap, unresolved or not an image are not counted.
`DesktopActions.ShareNote(name, path,
leaveOutPrivate)` refuses like `ExportNote` (path, inside, missing, exists, `Can't read <name>.`, `Can't write
<path>.`; same texts), writes with `WritePlainCopy` and says `Shared <name> as HTML: <path>`
(`DesktopActions.SharedText(name, path, leftOut)`); when images were left out over the total it adds
` (1 image left out: over 25 MB in total)` or ` (<n> images left out: over 25 MB in total)`. A sensitive note is
never shared: locked or open it is Refused/`Locked` with `<name> is sensitive. Make it plain to export it.`
(`ExportSensitiveText`) without any `Agree`, and nothing is written. `IFileDialog.SaveShareFile(suggestedName)`
adds `.html`. The More actions menu of a plain note has `Share` (a sensitive note has no item; `/share` shows the
sensitive text in red without a dialog): no note open: red `Open a note first.`; a dirty editor: `Save <name>
first.`; else `ShareDialog` (wraps `ConfirmDialog` through its `ChildContent`; the `Confirmation` it makes is not
passed on, `OnChoose` carries a `Choice`: the format and whether to leave out `#private` lines): `Share <name>?`,
the format buttons `HTML page` (pressed) and `PDF` (only when `DesktopActions.CanSharePdf`), the checkbox
`Leave out lines tagged #private` (checked), `Choose file…` / `Cancel`, Esc cancels. Choose file calls
`SaveShareFile("<shown title>.html")`; a cancelled save dialog shows nothing, else `ShareNote`'s text in the main status
line (accent Done, red otherwise). Job 1065: the page's `<title>` is the note's shown title (`MeetingNote.ShownTitle`),
and a meeting note's title line is written as `# <title> <date>` in the copy (`NoteTitleLine.WithShownTitle`), an old
`# <date>` too; the note file stays as it is.

**As PDF (#339):** Choose file calls `IFileDialog.SavePdfFile("<shown title>.pdf")` (adds `.pdf`), then
`DesktopActions.SharePdf(name, path, leaveOutPrivate)`: the checks, texts and page of `ShareNote` (`BuildShare`), then
`NoteHtml.ForPdf(html)`, the renderer and `NoteStore.WritePlainCopyBytes` (a temp file next to the target, then a move
that never overwrites). It says `Shared <name> as PDF: <path>` with the same ending for left-out images, or in red
`Can't make a PDF of <name>.` when the renderer fails or gives no `%PDF-`. It runs outside the one-at-a-time gate, as a
render may take up to 60 s: never refused as Busy, and `Main` stays usable meanwhile; it never refreshes.
`ForPdf` adds one fixed print `<style>` before `</head>`; the shared HTML page does not change. A heading stays with
what follows it, headings and images are not split, and an image is at most 190 mm high. WebKit ignores
`break-after: avoid`, so headings also reserve room through `::after`, and a heading right before an image shares an
inline-block line group with it; check page breaks in a real PDF after any change to that style. It also asks for the
grey behind code, which WebKit leaves out of prints by default.
`IPdfRenderer` (`Available`, `Render(html)`) has three implementations, picked once per app run in `Program.cs`:
`MacPdfRenderer` (a hidden `WKWebView` and its print operation, Objective-C runtime calls), `WindowsPdfRenderer` (a
hidden WebView2 controller and `PrintToPdf`, COM calls by vtable slot) and `UnsupportedPdfRenderer` (Linux: no PDF
button). Both real ones use a web view of their own with page scripts off, A4 with 56 pt margins, never block the
window's thread, and keep work files only in a new `context-pdf-<guid>` folder under the system temp folder, removed on
success and failure. No test names them (tests use `FakePdfRenderer`).
Rules (`DesktopSourceTests`): `WritePlainCopy`, `WritePlainCopyBytes`, `ReadImport`, `ReadImportImage`,
`ResolveImportImagePath` and `MaxImportTotalBytes` are named in `Context.Desktop` only in `DesktopActions.cs`, and no
`.razor` file matches `\b(File|Directory|Path)\.`.

## Sidebar icon strip

**Sidebar icon strip (job 608, was the sidebar bar of job 197):** `Main`'s first child of `.layout` is
`nav.activity-strip` (`aria-label="Sidebar"`, on `--frame`, like VS Code's activity bar), the same whether the left
sidebar is expanded or collapsed: the left toggle, then `ActivityStrip.razor` with the icon buttons `triage-open`,
`people-open`, `tags-open`, `todos-open` (job 331), `decisions-open` (job 488; a page since job 804), `settings-open` (`aria-label` and
`title` the page, one `aria-hidden` svg in `currentColor`; callbacks `OnTriage` … `OnSettings` to `Main`'s `Show*`),
stacked vertically as 42px rounded-square buttons (`border-radius: 8px`; the 24px sidebar toggles use `6px`) with 26px icons and a `2px solid var(--accent-strong)` focus ring. The strip column is 56px wide, the left toggle logo 30px. Only while
the left sidebar is collapsed (`Collapsed`), `ul.strip-pinned` (`aria-label="Pinned notes"`) follows with one
`button.strip-pin` per pinned row (`PinnedRows.Select`, the same rows as `NotesPanel`'s pinned list): `title` and
`aria-label` the shown title (`MeetingNote.ShownTitle` through `DesktopText.NoteName`, ` (locked)` for a sensitive
note), the visible text its first text element upper-cased, `aria-current="page"` for the open note; a click opens the
note through `OnOpen` (`Main.RequestOpen`) and the sidebar stays collapsed. While expanded the pinned notes show only in
the panel. Search moved to the top bar in job 218 (`NotesPanel.OnSearch` stays for saved searches). `NotesPanel` has no
bar, no logo and no visible "Notes" heading; the list `ul.note-list.recent-notes` carries `aria-label="Recent notes"`
(job 240).
Above the list, `nav.saved-searches` (job 207, `aria-label="Saved searches"`, only with entries; `DesktopSnapshot.SavedSearches`) has per entry `button.saved-search` (name through `OneLine`, cut, `title` the query; `OnSearch(query)`) and `button.saved-search-remove` (`×`, `aria-label`/`title` `Remove <name>`; `Actions.RemoveSavedSearch`, result in grey/red `p.saved-search-result`); `SavedSearchesUnreadable` shows red `Can't read saved searches.` instead. Job 696: each section with something to show (Saved searches, Pinned, and Recent whenever there are notes; `No notes yet` has none) starts with `h2.section-head`, the small grey h2 label, whose only child is `button.section-fold` (`type="button"`, the label after an `aria-hidden` chevron svg that CSS turns while folded, `aria-expanded`, `aria-controls` its body: `ul#sidebar-saved-searches`, `ul#sidebar-pinned`, or `div#sidebar-recent` holding the list or `p.recent-empty`). A click (or Enter/Space on the native button) toggles that body's `hidden` (it stays mounted, so the strip's pinned icons don't change) and saves the full folded set through `Actions.SetSidebarFolds`; a toggle made while a save runs is saved right after it. A new `NotesPanel` reads `State.SidebarFolds()` once in `OnInitializedAsync`; until then every section is open, and a toggle made before it loads wins. Each `button.saved-search` and note `button.name` starts with one decorative `svg.row-icon` (`aria-hidden`, `focusable="false"`, `currentColor`, no title or id: a magnifier, a page, or a lock for a sensitive note), then the label in `span.row-label` (cut with an ellipsis); the rows are `display: flex` with the icon in `--grey`. **Placeholders:** a box's placeholder says only what it is for (`New todo`, `Capture to inbox`), never a `Return to …` hint; Return still submits and there are no submit buttons.

## Tidy layout

**Tidy layout (job 192):** the Triage, People (job 239), Tags, Todos (job 331) and Settings buttons in `NotesPanel`'s bar are icon-only (inline `svg`, `aria-hidden`, `currentColor`; `aria-label` and `title` carry the name), note rows show no modified date, and `.top-bar` is a band (job 695: on the frame, with the `--frame` background and no border).

## Top bar

**Split view (job 806):** `button.split-open` (`Split view`) sits last in the top bar, after Pick a day, while a
note is open, no page is shown and the view is not split; see [split-view.md](split-view.md).

**Fixed top bar (job 607, job 695):** `.top-bar` is a row on the frame above the main and right cards, in every
theme: `Main` renders it as a direct child of `.layout`, right before `main.current-region` (never inside it), and
`.layout > .top-bar` takes `grid-column: 4 / 7; grid-row: 1`. `.layout` has two rows, `grid-template-rows:
max(var(--top-bar-height), calc(var(--caption-height, 0px) - 8px)) minmax(0, 1fr)`; the icon strip, the left
sidebar and its separator take `grid-row: 1 / 3`, the main region, the right separator and the right column
`grid-row: 2`. The bar has the `--frame` background, no border or margin, `position: relative` (not sticky: the
cards scroll below it, so it always stays) and `z-index: 2` (above the sticky editor bar's 1, below the sidebar
calendar's backdrop 4, the crash hint 5 and the dialog backdrop 10), so its popovers lie above both cards. Its
height is `--top-bar-height` (36px, set once on `.layout`, `box-sizing: border-box`). The main card pads 12px at
its top, the editor bar sticks at `top: 0` and `scroll-padding-top` is `--editor-bar-height`, so jump targets land
below the editor bar.

**The window never scrolls (job 1076):** `html, body` set `overflow: hidden` and `overscroll-behavior: none`, so the
window's content neither scrolls nor bounces; each panel (the main region, the sidebars, the icon strip, the open
recovery warnings, a dialog's list) scrolls by itself when its content is longer than its space. An absolutely positioned
element in a scrolling panel needs a positioned ancestor inside that panel, else it is placed from the document and
makes it taller than the window: `.current-region` is `position: relative` for that (the panels' `.visually-hidden`
lines). `.note-editor` is `position: relative` too, because the editor's pickers subtract their `offsetParent`'s box
but not its scroll, so that box has to scroll with the note. Neither gets a `z-index`, so the top bar's popovers stay
above them. The middle region cuts off what is past its side edges, so the three pickers (decision, todo move, note
link) stay inside it: `view.js`'s `placePicker` limits their width to the region's and takes their `left` from
`pickerLeft` (`region.js`), the caret's place or as far left of it as the picker needs. A popover needs a height limit
of its own, because nothing below the window's edge can be scrolled to: the top bar's `ul.search-pop-hits` and the note
header's `.page-menu` (More actions, job 1130, placed by `pagemenu.js`) end above the status bar in the smallest window
(480x360, also with the Windows caption height) and scroll by themselves.

**Windows title bar (job 583):** on Windows the page reaches into the title bar and only the system's caption
buttons (minimise, maximise, close) stay, in Windows' tall title bar (48 DIPs) so their middle lines up with the
top bar's buttons. `titlebar/titlebar.js` (`ContextTitleBar.start(inset, height)`, called once by `Main` when
`ITitleBar.Active`) sets `--caption-inset` and `--caption-height` (the buttons' width and height in CSS px) on the
root. The buttons sit on the window frame, never on a card: since job 695 they share the top bar's row, which is
at least `--caption-height − 8px` tall (plus `.layout`'s 8px top padding), so both cards start below them, and
`.top-bar` has one `padding-right: max(0px, calc(var(--caption-inset, 0px) - 8px))`, so its buttons end left of
them (the bar ends at `.layout`'s 8px right padding). The script
reports the top bar's rectangle, every control in it (`button`, `input`, `select`, `a`, `[role=button]`,
`[tabindex]`, at most 200), the right column's separator and every open popover or dialog as holes, the viewport
width, `devicePixelRatio` and the frame's colours (`.layout`'s background, the body's text), so the button glyphs
are chosen for the frame in every theme. It reports again, coalesced per animation frame and only when the report
changed, on resize, bar size changes, popovers opening or closing, theme changes (`data-theme`,
the editor's `context-theme` event, `prefers-color-scheme`) and a new device pixel ratio. `CaptionLayout.Plan` turns a report
into drag strips (the bar minus holes, and the frame strip right of the bar from the top edge down to the caption
height minus holes; in physical pixels, rounded outward) and button colours; with no bar it drags one 32 px strip
across the top. The page works unchanged when the script or the title bar is missing; macOS shows no change.

**Search pill (job 695):** `.top-bar` is a grid `minmax(max-content, 1fr) auto minmax(max-content, 1fr)`:
`.top-bar-start` at the start, `.top-bar-search` centred (`justify-self: center`, `min-width: 0`) and
`.top-bar-buttons` at the end. The outer columns share the room on both sides of the pill equally, so it stays
centred, and each is at least as wide as its buttons, so a narrow window shrinks the pill and its text is cut
(`text-overflow: ellipsis`) while every button stays reachable. `.top-bar-search` holds only `button.search-open`,
the pill: the magnifier svg, grey `span.search-open-text` `Search notes` and `kbd.search-open-key` with
`TopBar.SearchKeyHint` (shown only when not empty; `Main` passes
`keyBindings.Of(KeyAction.Search).Text(State.IsMac)`, so it shows `Cmd+Shift+U` on a Mac, `Ctrl+Shift+U`
elsewhere and the new key after a change in Settings). The pill keeps `aria-label`/`title` `Search`,
`aria-expanded` and the `searchButton` reference, so screen readers announce `Search` and Esc in the popover
focuses it. Its rules are unscoped: `border-radius: 999px`, `background: var(--panel)`, `border: 1px solid
var(--line)`, `color: var(--grey)`, `max-width: 480px`, and the accent `:focus-visible` ring; Cream's top-bar block
gives it the frame's dark colours. `.search-pop` is centred under the bar (`left: 50%`, `transform:
translateX(-50%)`).

**Top bar (job 198):** `TopBar` replaced the capture box at the top of the main area (since job 695 it is the
`.layout` child right before `main.current-region`, see above; not with `Can't read the data folder.`):
`.top-bar-start` (Back and Forward since job 582, below), the search pill (job 695, above) and `.top-bar-buttons`
with icon buttons in the order Today, Journal (job 703), On this day (job 1005, only with matches), Capture, Pick a
day (More actions left the bar in job 1130, see [More actions menu](#more-actions-menu))
`button.today-open` (`Today`), `button.journal-page-open` (`Journal`, job 703: stacked pages; `OnJournal`, which
`Main` binds to `ShowJournal`, the palette's `/journal`; no CSS rule of its own),
`button.on-this-day-open` (`On this day`, job 1005: shown only when `HasOnThisDay`, which `Main` sets from
`DesktopSnapshot.OnThisDay`; `OnOnThisDay` shows the On this day banner, which also opens the On this day page; see
[docs/on-this-day.md](on-this-day.md)),
`button.search-open` (`Search`, job 218: the magnifying glass; a `.search-pop` popover
with a `.search-pop-backdrop`, styled like `.capture-pop`, with one `input[type=text]` `aria-label="Search"`,
placeholder `Search notes`, maxlength 200, empty and focused on each opening; Return calls `OnSearch(text)` once
(`Main.ShowSearch`, empty text too) and closes, so the panel's input takes the focus; Esc closes and focuses
`button.search-open`; job 492: the input is 560px wide (`max-width: calc(100vw - 48px)`), and each `input` event
restarts an injected `ISearchPause` (`SearchPause.cs`, 250 ms `Task.Delay`; tests use `FakeSearchPause`, registered
in `DesktopFixture` and the `TopBarTests` constructor); when it elapses with a trimmed text of 3..200 characters that
is no tag filter or work item query, `OnLiveSearch` (a public `LiveSearch` wrapper, since `SearchView` is internal;
`Main` passes `State.Search`) runs once and the result shows under the input: grey `p.search-pop-count`
(`role=status`, full count), `ul.search-pop-hits` (`aria-label="Search results"`, at most `TopBar.MaxLiveHits` 8
rows, each a `button` with `span.name` (`NoteName`, also `title`) and grey `span.line` from `SearchPanel.SnippetOf`
with `<mark>`), then grey `Press Return to see all <n>.` over 8; grey `No notes contain <text>.` or red `Can't read
the search index.` instead. Other text removes the list; a result overtaken by a newer pause or a
close is dropped, and the previous list stays while the next call runs. A row (click, or ArrowDown from the input,
arrows stopping at the last row, ArrowUp from the first back to the input, Enter) calls `OnOpenHit((note, query))`
(`Main.OpenFromSearch`, so `Back to search` shows) and closes; Esc on a row closes and focuses
`button.search-open`; closing or Return cancels the pending pause; with no `OnLiveSearch` no pause starts),
`button.capture-open` (`Capture`, job 199: a hand-drawn "T" with an I-beam caret; a `.capture-pop` popover with one
`input[type=text]` `aria-label="Capture"`, placeholder `Capture to inbox`, maxlength 1000, focused on open, and a
`.capture-pop-backdrop`), and `button.day-pick-open` (`Pick a day`; job 213: a `.day-pick` month calendar with a
`.day-pick-backdrop` and no input: header `button.day-pick-prev`/`day-pick-next` (icon-only, `Previous month`/`Next
month`, disabled on January 1900/December 2100) around `.day-pick-month` (`MMMM yyyy`, invariant, also the
`table[role=grid]`'s `aria-label`); columns an empty week header then `Mo`..`Su`; always 6 rows from the Monday on or
before the 1st, each a `th.week[role=rowheader]` (`ISOWeek` of its Monday, `aria-label` `Week <n>`) and 7
`td[role=gridcell]` > `button.day` (`aria-label` and `title` `dddd, d MMMM yyyy`, plus the markers in words, job 1171
below; `outside` for other months, still clickable; disabled outside 1900-01-01..2100-12-31); `TopBar` parameters
`Today` (`today`, `aria-current="date"`) and `Selected` (`selected`, gridcell `aria-selected="true"`;
`Main.SelectedDay`: the open note's day when its name is exactly `yyyy-MM-dd`, else null, job 216). Each opening
starts on `Selected ?? Today` with that day as the one `tabindex="0"` day (roving tabindex) and focuses it; arrows
move ±1/±7 days, PageUp/PageDown ±1 month (day clamped), never outside the range, the shown month follows; a click or
Enter calls `OnPick` once and closes (a later event finds it closed). Job 948: on its first render `DayPicker`
prevents the browser default (page scrolling) on `table.day-pick-grid` for exactly the keys it moves by
(ArrowLeft/Right/Up/Down, PageUp, PageDown) through `EditorInterop.PreventKeys` and `wwwroot/keys.js`, and releases
it on dispose (Esc, a pick, the backdrop); Home, End, Tab, Enter and Escape keep theirs, and Esc still bubbles. Date maths in `MonthGrid.cs`; styles only
theme variables, `.day.today.selected` keeps an inner ring). Job 289 moved the popover into `DayPicker.razor`
(parameters `Today`, `Selected`, `OnPick`, `OnClose`, optional `OnToday`; rendered only while open, so each opening
is a new instance; Esc inside `.day-pick` or the backdrop calls `OnClose`), shared with `DayAppointmentsPanel`; the
top bar passes no `OnToday`, so it has no `button.day-pick-today`. Job 1171, in both calendars: `span.note-mark` (a
dot) marks a day with a daily or meeting note, `span.appointment-mark` (a flat bar) one with appointments; both are
empty, `aria-hidden` and `currentColor` (with a transparent outline for forced colours), and the label says them in
words (`Wednesday, 18 November 2026, has notes, 3 appointments`). Days outside 1900..2100 get none. The note days come from the snapshot's note names alone
(`MeetingNote.NoteDay`: `yyyy-MM-dd`, `meetings/yyyy-MM-dd …` and the old top-level `yyyy-MM-dd <title>`; locked notes
too). The numbers are `DesktopState.MonthAppointments` (files and the feed's cached copy, `CalendarStore.Counts`, never a
download) plus, when Outlook is on, `OutlookMonth` (see Outlook in [desktop-features.md](desktop-features.md)), added
without removing duplicates, as in the day's list. `DayPicker` is a `StateComponent`: it opens and pages without
waiting, the markers follow, every `State.Changed` reads them again (the old ones stay meanwhile, month and focus too),
and an answer for a month no longer shown, or after closing, is dropped. An Outlook that can't be read shows
`p.outlook-status` (`OutlookStatusLine`, `role="status"`) under the grid; nothing shows while it is still being read or
busy with another read. Esc, the backdrop or the button
closes a popover; opening one closes the others, so at most one is open. `Main.ShowToday` (the `Today` button and `/today`, job 216) opens today's daily note in the page editor as
`/today` describes (created when missing; another dirty note saved first, else the discard dialog; today's note
itself stays as it is and a shown page closes). At start `Program.cs` calls `DesktopActions.AutoOpenToday()`, which
ensures today's note like `OpenDailyNote()` and offers it through `DesktopState.OfferStartNote(name)` (a failure
offers nothing); `Main` takes it (`TakeStartNote`) in `OnInitialized` and after every `State.Changed` once a snapshot
exists, and opens it only while no note is open and no page, dialog or edit field is shown, else drops it.
At the first start of a new release the newest changelog note is offered instead of today's note (job 1062, see
[changelog-notes.md](changelog-notes.md)).
`PickDay(DateOnly)` (job 212) works like `/today` for that day: it opens the day's daily note (`yyyy-MM-dd`) in the
page editor through `Actions.OpenDailyNote(day)` (`DailyNote.Ensure` with `DailyNote.Compose` for that day; the
no-argument `OpenDailyNote()`/`DailyNoteName()` use the local clock's day), the `running` gate and `ShowDaily`
(accent `Created <name>`, red failure text, the unlock flow for a sensitive note). The open note of that day stays
as it is; another dirty note is saved first (`KeptUnsaved`), and when that fails the day waits in
`pendingPickedDay` behind the `Discard changes to <name>?` dialog. There is no read-only day view and no dashboard: `CurrentPanel` was
removed in job 216.

**Search shortcut (job 681):** the search key (default Ctrl/Cmd+Shift+U, see docs/key-bindings.md; `u` or `U`, no Alt) on
`.layout` opens the Search popover through
`TopBar.OpenSearch(text)`: like the icon it closes the other popovers and the menu and focuses the input, with `text`
as its value, and a non-empty text starts the live-search pause as an `input` event would; when the popover is
already open it keeps its typed text and only focuses the input again. `Main.SearchKey` asks the shown page editor
for its selection (`NoteEditor.SelectedTextAsync`, empty when not mounted, disposed or `Sensitive`; the bundle's
`selectedText` answers only while the editor has the focus) only when a note is open and no page is shown, and
makes it one line with `SearchShortcut.Prefill` (C0/C1 controls and whitespace runs become one space, trimmed, cut to
200 UTF-16 chars without splitting a surrogate pair); a page, no note or a sensitive note opens it empty. It does
nothing while the palette, the quick switcher, the discard, delete, rename, mark, unseal, share or restore dialog is
open, or while `running`. The default Ctrl/Cmd+Shift+F (see docs/key-bindings.md) stays with focus mode: every letter that hints at search is taken by the
app, the editor, the web view or the OS, and U is in none of those lists (the reasons are in the job's spec).

**Back and Forward while split (job 806):** each pane keeps its own `NoteTrail`; Back/Forward and `CanGoBack` use
the active pane's trail (see [split-view.md](split-view.md)). A step to a note or page that the other pane shows makes
that pane active.

**Back and Forward (job 582):** `.top-bar-start` holds `button.note-back` and `button.note-forward` (icon-only arrows,
`aria-label`/`title` `Back` and `Forward`, fixed texts only), `disabled` while `TopBar`'s `CanGoBack`/`CanGoForward`
is false; a click calls `OnBack`/`OnForward` (`Main.GoBack`/`GoForward`). `Main` keeps one `NoteTrail`
(`NoteTrail.cs`, in memory only, never written) per pane: the notes and pages it showed in this session plus a position,
at most `NoteTrail.MaxEntries` (100, the oldest goes first, with what it kept). `Record` calls `Visit(shown)` for every
note, page and panel opened (`PaneShown`: the page, its subject and the note under it). What shows already adds nothing,
and a new entry drops every later one. Another text, filter or tag in Search, Glossary, Decisions or Tags updates its
entry; another board, appointment, question, tag panel or find result is a new one. `Renamed(old, new)` follows a rename
or move of the open note (its subpages' entries take the new prefix). `BackTarget(exists)`/`ForwardTarget(exists)` give
the nearest earlier/later entry; a note that is gone from `Snapshot.Notes` and `Snapshot.Sensitive` is skipped, and
without a target the button is disabled.
A step to a page (`ShowStep`) leaves the pane's note mounted under it with its unsaved text; a panel's entry brings its
note back below the panel when it can. A step that replaces the note runs like `RequestOpen`: `KeptUnsaved()` first, else
the `Discard changes to <name>?` dialog with the step in `pendingStep` (Discard steps and moves the position, `Keep
editing` changes nothing).
**What a page keeps (job 1150):** pages and panels derive from `PageComponent` (`JournalPanel` does the same by hand).
When one goes it leaves a `PageState` (`PageState.cs`) in its entry's `PageSlot`, and takes it when it is made again:
Search its texts, dates, the save field and the row opened; Glossary, People and Tags their filters; Decisions its tag
and the rows shown in full; a question its draft, and the choice only while a hash of the question and its options is
the same (else `The question changed. This is how it is now; choose again.`); Triage its form while its line is still
there; an appointment the typed note title; the mail digest its rows, without reading mail; the Journal its oldest day.
The rows themselves are read again. Settings keeps nothing, so no key or token typed there stays. A new page with typed
text needs a `PageState` of its own; it holds no note text, clips texts to their field, and is never written to disk.
A question's fields have no limit of their own, so a text there over 10,000 characters comes back cut.
The mail digest's `MailState` is the object its page works on: a page shown again while a read or an Accept still runs
shows it running, with the buttons disabled, and renders its result.
**Scroll places:** an entry has the scroll top of its pane's region (`main.current-region` or the pane), read by
`KeepPlace` before anything replaces it. `PageComponent` reports `OnShown` once, after the render that shows its first
load, and `Main` then sets the place once; a page left before that is not scrolled. A note that a page covered gets its
place back too, also when its editor mounts again (`NoteEditor.ScrollTop`); a note replaced by a note opens at the top.
**Dialogs:** nothing steps while a dialog is open, also one that opens while the step still waits. `ConfirmDialog` and
every other dialog render `DialogMark`, which counts itself in `OpenDialogs` until it is disposed; a new dialog
component needs one.
The layout div's `@onmouseup` maps `MouseEventArgs.Button` 3 to Back and 4 to Forward (other buttons render
nothing); none of them acts while an action runs or the discard, delete or another dialog, the palette or the quick
switcher is shown. Its `@onmouseup:preventDefault` is set for every button, since Blazor can't prevent per button; a
mouse up has no other default action in the web view, and preventing it keeps WebView2's own history navigation on the
side buttons from reloading the page.

## More actions menu

**More actions menu (job 200, a pill in the note's header since job 1130):** `button.page-menu-open` (three dots,
`aria-label`/`title` `More actions`, `aria-haspopup="menu"`, `aria-expanded`) is the last pill of the header's
top-right group, after `Inline code` and `Code block`. It opens `div.page-menu[role=menu]` with a
`.page-menu-backdrop`. `PageMenu` renders both in `div.page-actions`, which `NoteEditor` puts last in
`div.editor-bar`, whatever the editor's state (still loading, failed, a note that can't be read or unlocked). `Main`
gives `PageActions` (empty: no pill), `PageActionsDisabled` (`running` or an open Rename/New subpage/Move form) and
`OnPageAction` to the single editor, or to the active pane's editor only. The menu and the top bar's Search, Capture
and Pick a day close each other (`TopBar.OnPopover`, `TopBar.ClosePopovers()`, `NoteEditor.OnMenuOpen`,
`NoteEditor.CloseMenu()`). `PageAction(id, label, checked)` is a
public record (a parameter type must be public); its id is the item's class, `checked` non-null makes a
`menuitemcheckbox` with `aria-checked`. `Main.PageActionsFor(snapshot)` builds the list: none while a page
(Triage, People, Tags, Settings, Appointment) is shown and with no note open; `end-day` then `standup` first on today's daily note (`DailyNote.NameFor(Snapshot.Today)`); for a plain note `rename`,
`delete`, `history`, `clean-escapes`, `pin`, `focus`, `summarize` (job 1096, see [ai.md](ai.md)), `suggest-todos` (job 1101,
see there too), `new-subpage`, `move`, `outline-note` (on an outline note or an empty prose note), `open-external`, `export`, `share`, `mark-sensitive` (when
supported); for a sensitive note `rename`, `delete`, `history`, `clean-escapes`, `pin`, `focus`, `summarize`, `suggest-todos`,
`make-plain`, `lock`. `Main.RunPageAction(id)` (the bound handler)
runs the chosen one. Keys in the menu (default prevented): opening focuses the first item, ArrowDown/ArrowUp
move and wrap, Return or Space runs the focused item, Esc or Tab closes the menu and focuses the … button.

**Placement (job 1130):** `.page-menu` is `position: fixed` and hidden until `wwwroot/pagemenu.js`
(`ContextPageMenu.place`, called through `EditorInterop.PlacePageMenu`) sets its place with `element.style`: under
the pill, right edges aligned, at least 8px from the window's left, right and top edges and ending above the status
bar, where it scrolls by itself. With less than 160px below the pill it moves up until it has 160px. A window resize,
a scroll or a size change of `.editor-bar` (the sidebars fold after a resize) places it again; closing or disposing
the menu calls `release`. `.editor-bar:has(.page-menu)` gets `z-index: 6` while the menu is open, so its backdrop also
covers the top bar and the sidebars. In a narrow header the title shrinks first, then `.format-bar`; the pill is
`flex: none`, so it is never cut.

## Quick capture

**Quick capture:** the capture box is gone (job 198); capture is the palette's `/capture <text>` or the top bar's
Capture popover (job 199). Both run `Main.CaptureAsync(string text)` (`Task<bool>`, true when Done; the only
`Actions.CaptureText(` call in `Main.razor`): `CaptureHeld`, the `running` gate, `CaptureText`, the main status line
and `Captured()`. `TopBar` gets it as `[Parameter] Func<string, Task<bool>> OnCapture` (a plain `Func`, so
`CaptureAsync` calls `StateHasChanged` itself); Return in the popover awaits it and closes the popover and clears the
field only on true, otherwise text and popover stay. The source rule "Actions only from event handlers" lets a method
that calls `Actions` be called by another method only when that caller is itself a bound handler. It calls
`DesktopActions.CaptureText(text)` once and answers in the main status line:
`CaptureText` cleans the text with `Inbox.Clean` (empty: Refused `Type something to capture.`; over 1000: `A
capture can be at most 1000 characters.`), refuses a sensitive inbox without any key-store call (`inbox is
sensitive. Nothing was captured.`) and then calls `Inbox.Capture` with the injected local clock (`Func<DateTime>`
constructor argument; `Program.cs` passes `() => DateTime.Now`, `DesktopFixture` `LocalNow`): Done `Captured.`
and a refresh, `inbox is too large. Nothing was captured.`, `inbox kept changing on disk. Nothing was captured.`,
or Failed `Can't write inbox. Nothing was captured.` (test hook `BeforeCaptureSave`, run before every save
attempt). The palette's `/capture <text>` runs the same action and answers in the main status line (`/capture`
alone: red `Type /capture <text>.`). It asks `Main.CaptureHeld` first:
with the plain inbox note open and unsaved changes nothing is written and the line is red `Save <name> first.`
After a capture `Main.Captured` calls `NoteEditor.ReloadAsync` when the inbox is open
without unsaved changes: the note is read again and the page editor mounted with it, without taking the focus,
so the new line shows and a later save is not refused as changed on disk; another open note is left alone.

## Inbox triage

**Inbox triage (job 179):** `TriagePanel` (`/triage`, argument ignored, or the `Triage` icon button in `NotesPanel`'s
bar; `Main`'s `page`, a page under the top bar, hidden by the ×, Esc or opening a note or the current
view) shows the first line of `DesktopState.Triage()` (`InboxTriage.Items`: every `- ` line; text without the
`- `, a leading `yyyy-MM-dd HH:mm ` stamp, shown grey, and a final ` snooze:yyyy-MM-dd`; lines snoozed past today
are left out and counted, due snoozed lines come first by day, then file order), `<n> left` and the buttons
`Note (N)`, `Todo (T)`, `Delegate (W)` (job 243), `Add to note (A)`, `Drop (D)`, `Later (L)`; the keys n/t/w/a/d/l (any case, outside a text
field, whose keys stop at the field) do the same, 1/2 pick Tomorrow/Next week in the Later form, Esc closes the
form or the panel, Enter in a field submits, and after every Done the next line shows with the focus on the panel.
Job 897: an item's text has every control character (a lone `\r`, `\t`, U+0007 and the like) as a space, so the
shown line, the form prefills and the text a triage action writes (to a note, a todo, a delegated todo, an append,
a snoozed line) hold spaces; the line in `inbox.md` stays as it is until an action rewrites it.
Empty: grey `The inbox is empty.` plus ` <n> lines are snoozed.` (` 1 line is snoozed.`); a sensitive inbox: red
`inbox is sensitive. Nothing to triage.` with no key-store call. The actions are `DesktopActions.TriageToNote`
(title pre-filled, cut to 100; `# <Title>\n\n<text>\n` via `CreateWithText`), `TriageToTodo` (empty date: today),
`TriageAppend` (name matched like `/open`; `- <text>\n` after a missing final newline, via `ReadForEdit` +
`SaveIfUnchanged`; the inbox is refused with `Pick a note other than inbox.`; a sensitive target is read by the
panel through `DesktopState.ReadSensitive`, re-sealed through the `SaveNote` path and closed in the session
again afterwards unless it was held before), `TriageDrop(item, Confirmation?)` (ConfirmDialog `Drop this line?
<text>`) and `TriageSnooze` (a day after today; the line is rewritten in place). Every target write first checks
that the inbox still holds the exact line (else Refused `That line is no longer in the inbox. Nothing was
done.`); the line is removed (`InboxTriage.Remove`, first equal line, other bytes, CRLF and BOM kept) only after
the target was written, and when that fails the result is Failed/`LineKept` `Saved to <target>, but the line is
still in the inbox.` (test hook `BeforeTriageRemove`). `Main.TriageHeld` (the panel's `Guard`) refuses with `Save
<name> first.` while the open inbox or the open target has unsaved changes; `Main.Triaged` reloads an open clean
inbox or target (a sensitive one through `ShowSavedAsync`). Job 1004: flagged Outlook mail arrives as ordinary inbox lines
(`Mail from <sender>: <subject> (received <date>) [Open in Outlook](outlook:<EntryID>)`, see docs/desktop-features.md
"Flagged mail") and is triaged like any other line; a removed line is not added again while the mail stays flagged.

## Waiting for

**Waiting for (job 243, Core `WaitingFor.cs`):** a todo whose text starts with `waiting: @[Full Name] <text>`
(`WaitingFor.TryParse`: optional leading whitespace, `waiting:` ignoring ASCII case, optional spaces/tabs, then a
valid `@[Name]` mention right there; `Person` normalized, `Rest` trimmed) is a waiting-for todo; its due date is the
follow-up date and nothing else is stored (`todos.json`, `context.db` unchanged). `TodoPanel` leaves open ones out
of `ul.todo-list` and shows them, same rows and order, in `section.waiting-for` (`h3` `Waiting for`,
`ul.waiting-list`) below it, only with rows. `PersonView.Waiting` holds the open stored ones waiting on the person
(`aliases.PersonKey`), left out of `OpenTodos`; `PersonPanel` shows them as `Waiting for` before `Open todos`.

## Topics for the next 1:1

**Topics for the next 1:1 (job 253, Core `TopicParser.cs`, `MeetingTopics.cs`):** a line outside fences that is
optional spaces/tabs, optionally `-`/`*`/`+` and one space, optionally `LATER` or `NOW` and one space (job 602, before
it `[ ]`), then `next:` (ASCII,
ignoring case), optional spaces/tabs and an `@[Name]` mention right there (the `WaitingFor` rules) is a topic
(`ParsedTopic(Line, Person, Text, Raw)`; text after the mention collapsed, trimmed, cut to 1000; empty or `DONE`:
none). `TagIndex.Topics()` gives `NoteTopic(Note, Line, Person, Text, Raw)` rows; `MeetingTopics.For(topics,
aliases, names)` keeps those whose person resolves (`PersonKey`) to one of `names`, ordered by that name's first
position, then note ignoring case, then ordinal, then line. `MeetingTopics.Complete(store, topic, history?)`
works like `NoteTodos.Complete` (same `NoteTodoResult` and texts) and rewrites the line to `TopicParser.DoneForm`:
`LATER`/`NOW` → `DONE`, `- next:` → `- DONE next:`, bare `next:` → `- DONE next:` (indent kept). `PersonView.Topics` (never
counted for `Kind`) shows in `PersonPanel` as `Topics` (`ul.person-todos.topics-list`, `li.topic`) before `Waiting
for` (alone when there are no mentions); `AppointmentPageView.Topics` (`DesktopState.AppointmentPage`, the
attendees, under the index lock) shows in `AppointmentPanel` as `section.topics` (`h3 Topics`, rows `Person: text`)
above `h3 Notes`, only with rows and a readable index. Each row: `input.done` asks through `ConfirmDialog`
(`Mark this topic done?`), then `DesktopActions.CompleteTopic(topic, confirmation)`; a non-Done result is the red
the status bar; `button.topic-note` opens the note. `OpenMeetingNote` passes `DesktopState.TopicsFor(attendees)`
to `MeetingNote.Ensure` when the note doesn't exist yet. The CLI is unchanged.
