# Split view

Job 806 (story #729, decision record [729](decisions/729-split-view.md)): two panes side by side in the desktop app.
Job 1144 (story #731, decision record [753](decisions/753-split-view-pages-in-panes.md)): a page opens in one pane, and
Cmd+click (Ctrl+click outside macOS) opens in the other one. Job 1156 (backlog item #886, decision record
[755](decisions/755-pages-come-back-after-a-restart.md)): the pages come back after a restart.

## Opening and closing

- `TopBar` shows `button.split-open` (`type="button"`, `aria-label`/`title` `Split view`, last in the
  bar, after Pick a day) while `Main.CanSplit`: a note is open, no page is shown and the view is not split. A click
  (`OnSplit`, `Main.OpenSplitPicker`) opens the quick switcher with `splitPicking` set; its pick (`SwitchTo`) or the
  note it creates (`SwitchCreate`) goes through `Main.OpenSplit`: the open note moves to the left pane and the pick
  opens in the right pane, which becomes active, 50/50. Picking the open note only focuses it. Esc or a click
  outside (`CloseSwitcher`) splits nothing and saves nothing.
- That list also offers the pages that need no subject (`PaneShown.Offered`), each row marked `page`: Inbox triage,
  People, Tags, Settings, Search, Mail digest, Journal, Done log, Todos, Glossary, Decisions, On this day, Week review
  and Similar notes. A picked page (`SwitchToPage`, `OpenSplitPage`) opens fresh in the right pane, once the open note's
  unsaved text is saved; when that save fails, nothing splits. Week review or Similar notes that already stand above
  the open note are not opened twice: nothing splits, and the note takes the focus.
- Each pane has `button.pane-close` (`Close pane`) in its `.pane-head`. `Main.ClosePane` makes that pane active,
  saves its unsaved text first (`KeptUnsaved`; when the save fails `Discard changes to <name>?` asks, and Discard
  closes it through `pendingPaneClose`), then `ShowNote(null)` collapses the split: the pane goes with its page, and
  the other one is the single view with whatever it showed, its note, its page and its own trail. It also takes the
  keyboard focus: its editor, or the window's layout when a page shows there. After a close nobody asked for (a lock,
  a note gone outside the app) it takes the focus only when nothing else holds it (`ContextEditor.focusLost`).
- `ShowNote(null)` while split always closes the active pane instead of showing no note: a delete, a note marked
  sensitive, a lock (`Locked` closes each sensitive pane; an idle sensitive note in either pane locks after its
  text is saved), a journal note that can't be bound again. The survivor keeps its editor, with its unsaved text.
  When a page covers the note that is deleted, locked or gone, the page stays and only the note leaves the pane, with
  a discard question that waited for it. A question about the active pane's note stays when only the other pane's note
  goes (`KeepingQuestion`).
- A delete and Mark sensitive close the note by its name in whichever pane holds it once they are done (`DropHeld`): a
  page or note opened meanwhile stays.
- A shown note deleted or renamed outside the app (`OnStateChangedAsync`, `ClosePanesGone`, not while an action
  runs) closes its pane; a note the journal opened is left alone.

## Panes and the active pane

- Not split, the note area is the single page exactly as before (no `split` class, no `.note-pane`, no `setSplit`).
- Split, `.note-area` and `.layout` get `split`; the note area holds two `div.note-pane` (`role="group"`,
  `aria-label` the title of the pane's page, or its note) with `div.pane-divider` between them. Each pane is keyed by
  its `PaneView`, also when the view isn't split, so opening or closing a split and making the other pane active mount
  nothing again. In a pane the header comes first, then its page or panels, then the note (`div.pane-note`, `hidden`
  while a page covers it). Each pane scrolls itself.
- `Main`'s open-note fields (`openName`, `openSensitive`, `journalNote`, `editor`, `trail`, `editorGeneration`,
  `outline`, `openBodyEmpty`) always describe the active pane; the `other*` fields hold the other one, and
  `SwapPanes` exchanges them. `LeftEditor`/`RightEditor` route each pane's `@ref` to `editor` or `otherEditor`.
- A `pointerdown` or `focusin` in a pane makes it active (`ActivatePane`; nothing happens while a question is open
  or an action runs). The active pane has the class `active`, `aria-current="true"` and a 2px `--accent-strong` top border (the plain `--accent` is kept out of `app.css`).
- Only the active pane renders the panels above and below its editor (breadcrumb, toolbar and rename field,
  sources, subpages, history, person, item and links panels, as before). The outline, More actions (the pill is only
  in the active pane's header, job 1130), Back/Forward (one `NoteTrail` per pane; `CanGoBack` reads the active one)
  and Mod+S follow the active pane; each editor saves only its own note.
- Every plain open (sidebar, switcher, palette, link, Back/Forward, Today) goes into the active pane. A note never
  shows in both panes: opening the other pane's note makes that pane active (`RequestOpen` and `ShowNote`), also when a
  page covers the note there or when it was clicked in the Journal. Nothing is saved or asked for that, also for a
  person's mention and a link that creates its note.
- Focus mode while split keeps both panes and hides the strip and both sidebars; `.layout.focus.split >
  .current-region` is not capped at 72ch.
- A rename or move shows the new name in the pane that holds the note by then, so a page or note opened while it ran
  stays. After it, the other pane reads its note again when it has no unsaved text, since the link rewrite may have
  changed it.

## Pages in a pane

- A page is every value of `Page` plus the Review, Tag, Find and Similar panels, which stand above their pane's note.
  What a pane shows, with its page's tag and search text, is a `PaneView`; `Main` holds `view` for the
  active pane and `otherView`.
- A page opens in the active pane and covers only that pane's note, which stays mounted. Closing the page shows the
  note again. A pane without a note (its note was deleted or locked, or the split was opened for the page) closes with
  its page, and shows no "No note open" line below one of the four panels.
- No page shows twice. Asked for again, it is shown in the pane that has it, and that pane becomes active. Search,
  Glossary, Decisions and Tags exist once and take the new text or tag. An appointment, a board, a tag, a find result
  and a question are the same page only for the same subject, so two boards can stand side by side.
- Back and Forward step through notes and pages in the order the pane showed them (job 1150, record 754), one trail
  per pane and the same without a split; a step stays in its pane. When the other pane shows the note or page of the
  step, that pane becomes active instead: nothing is saved or asked, the first pane keeps what it shows, and neither
  trail moves. Search, Glossary, Decisions and Tags take the entry's text or tag there. A pane opened by a split starts
  an empty trail, and closing a pane drops its trail. How a page comes back is in [desktop-pages.md](desktop-pages.md).
- `×` on Decisions is a Back step, and so is `Back to search` when the entry before the note is that search. A search
  result opened from the top bar, or a note opened in the other pane, has no such entry: `Back to search` then shows the
  search, in the other pane when it is open there, and leaves the note where it is. `×` on a question's page, and
  deciding it, lead to Decisions, as a Back step when that is the entry before. With Decisions in the other pane they
  close the question's page, and Decisions keeps its own tag unless the question's page came with one.
- `×` on any other page or panel shows what is under it. When the entry before, else the one after, is just that, the
  trail moves there; else it becomes a new entry. A Journal closed over a page that the other pane now shows gives its
  pane back to the note.
- The outline, More actions and Focus mode need the active pane to show its note: with a page there they are gone, with
  only one of the four panels they stay. The theme preview lasts while Settings is open in either pane.
- What a page writes into a note of either pane follows the rules for the open note: its unsaved text is saved first,
  or the write is held back, and a clean note shows the written text. A question's page and Verdict's offers save
  first (`Guard`, `QuestionHeld`) and hold the write back only when that save fails (red `Save <name> first.`). An offer
  saves before its dialog opens, so the dialog shows what is written; a question whose text or options changed with the
  save is not decided, and the page shows it as it is now. A review date and a merge are held back while the note has
  unsaved text.

## Cmd+click: the other pane

- `PaneClick` reads the modifier of a click (Cmd on macOS, Ctrl elsewhere, `State.IsMac`). The components with buttons
  that open something inherit `ClickComponent` (through `StateComponent` or directly), which puts the modifier there
  for the length of the click's handler; `Main` reads it once, where the open starts (`OtherAsked`). In the editor
  `opensOther(event)` in `view.js` passes it with `OnLink`, `OnTag`, `OnPerson` and `OnDecision`. Enter on a chip and
  every open by keyboard, the quick switcher and the palette mean the active pane.
- The other pane is the one that was not clicked in; for a click outside both, the one that is not active. It becomes
  active, and the clicked pane keeps its page, filter and search text.
- With one pane it opens a split, 50/50, with what was shown on the left and the new content on the right. Nothing
  splits when the note can't be read or created, or when the open note can't be saved (red `Save <name> first.`).
  With neither a note nor a page open it is a plain click, and on what the pane shows already it does nothing.
- On a web link it opens the browser, as without a split.

## The divider

- `div.pane-divider`: `role="separator"`, `aria-orientation="vertical"`, `aria-label="Resize panes"`,
  `tabindex="0"`, `aria-valuenow` the left pane's width in percent, `aria-valuemin` 20, `aria-valuemax` 80.
- A primary-button press asks the bundle for the split note area's box (`ContextEditor.splitBox()`, `[left,
  width]`); each move on `.layout` sets the divider to the pointer's place, rounded and clamped to 20-80, and calls
  `ContextEditor.setSplit(percent)` (CSS variable `--split-left`) without a render. A release, a cancel or a move
  with no button pressed ends the drag.
- ArrowLeft/ArrowRight move it by 5 (`SplitLayout.Step`), Home/End go to 20/80; a key that changes nothing renders
  nothing.
- `setSplit` ignores anything but an integer from 20 to 80; without a document it does nothing.

## The saved layout

- `settings.json` holds `"split":{"left":"<name>","right":"<name>","divider":N,"leftPages":[…],"rightPages":[…]}`
  (`SplitLayout` in Core, `SettingsStore.ReadSplit`/`SaveSplit`; every other property kept, null removes it). A pane
  without a note has no name, one without a page no pages property, so a split of two notes looks as it did before
  job 1156. Without a split only the open pages are saved, as `"split":{"pages":[…]}`; a note alone is not saved.
- A page is `{"page":"<word>"}` (`SplitPage`, whose words are fixed and not the names of `Page`). A board, a tag panel,
  an appointment and a question also have `"subject"`, an appointment `"day":"yyyy-MM-dd"`. The order is the page, then
  Week review, the tag panel and Similar notes.
- What is typed or chosen in a page is never saved: no search text or date, filter, chosen tag or form. A Find result
  is not saved either: its pane keeps its note, and one with nothing else is left out. The Journal is saved without the
  page it was opened over.
- `SaveSplit` refuses an empty name, a pane with neither a note nor a page, and the same note twice (names compared
  ignoring case). `ReadSplit` never trusts the file: an unknown page, a subject that is missing, malformed or over 500
  characters, more than one page with its three panels in a pane, and a page the left pane has already are left out; a
  divider out of bounds or not a whole number becomes 50; null when nothing is left.
- `SplitWatch` (renders nothing) runs after each render of `Main` and calls `Main.SaveSplitAsync` once whenever the
  layout shown (`CurrentSplit()`) differs from the one the last save settled (`splitSettled`): split opened, a pane's
  note or page changed, a rename or move of a shown note, the divider moved (once at the end of a drag), a pane or the
  last page closed (saves null when a note alone is left). `SaveSplitAsync` writes through `DesktopActions.SetSplit` (no
  refresh) and writes again when the layout changed meanwhile. `SetSplit` is never `Busy` (job 1158): it waits for the
  write of an action that runs, and an action started meanwhile, such as ticking a todo, waits for it. A refused or
  failed save shows red `Can't save the split view.` in the status bar and keeps the layout for the session; the next
  change tries again.
- At start (`TakeSplit`, once the first snapshot is there and before today's start note is offered,
  `DesktopState.SplitSetting`, which never throws) each pane gets its pages and its note, if that exists
  (`Snapshot.Notes` or `Snapshot.Sensitive`). Both panes have something → the split comes back with the left pane active
  and the saved divider, and the start note is not opened; one has → it is the single pane, and that is saved; neither
  → the start is the same as without a saved layout (the stale value stays in the file). A page whose board, appointment
  or question is gone shows its own empty or closed state. Coming back writes nothing by itself, not to the recent notes
  either, and the inactive pane takes no focus (`PaneView.Quiet`). A question comes back over the Decisions view, so
  its `×` leads there.
- The active pane's note, or its Inbox triage, Mail digest or Search, takes the keyboard focus as it opens; beside any
  other page the window (`.layout`) takes it (`focusRestored`), so the app shortcuts work without a click.
- Pages that come back alone get today's start note under them (`PutUnder`), so closing them shows it. While a page
  that came back still shows (`RestoredShown`), the automatic briefing doesn't take its place: the status bar says
  `Today's briefing is ready: …`.

## Narrow panes

- From 280 to 479px, Settings, Search and Triage scroll only down: rows wrap and their buttons and fields move below. A
  board keeps its columns side by side, at least 180px each, and only `.board-columns` scrolls sideways. The rules in
  `app.css` are plain flex wrapping; `container-type` on a pane would keep Settings' and Triage's confirmations inside
  it, and they cover the whole window.

## Known limits

- A drop or paste into the inactive pane without a press first acts on the active note.
- After a restart pages come back fresh, and the trails and what pages keep for Back and Forward are gone.
