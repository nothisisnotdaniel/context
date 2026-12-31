# Split view

Job 806 (story #729, decision record [729](decisions/729-split-view.md)): two note panes side by side in the desktop
app.

## Opening and closing

- `TopBar` shows `button.split-open` (`type="button"`, `aria-label`/`title` `Split view`, last in the
  bar, after Pick a day) while `Main.CanSplit`: a note is open, no page is shown and the view is not split. A click
  (`OnSplit`, `Main.OpenSplitPicker`) opens the quick switcher with `splitPicking` set; its pick (`SwitchTo`) or the
  note it creates (`SwitchCreate`) goes through `Main.OpenSplit`: the open note moves to the left pane and the pick
  opens in the right pane, which becomes active, 50/50. Picking the open note only focuses it. Esc or a click
  outside (`CloseSwitcher`) splits nothing and saves nothing.
- Each pane has `button.pane-close` (`Close pane`) in its `.pane-head`. `Main.ClosePane` makes that pane active,
  saves its unsaved text first (`KeptUnsaved`; when the save fails `Discard changes to <name>?` asks, and Discard
  closes it through `pendingPaneClose`), saves the other pane, then `ShowNote(null)` collapses the split: the other
  pane's note is the single page with its own trail.
- `ShowNote(null)` while split always closes the active pane instead of showing no note: a delete, a note marked
  sensitive, a lock (`Locked` closes each sensitive pane; an idle sensitive note in either pane locks after its
  text is saved), a journal note that can't be bound again. The survivor is saved first (`SaveOtherPane`), because
  its editor mounts again in the single page.
- A shown note deleted or renamed outside the app (`OnStateChangedAsync`, `ClosePanesGone`, not while an action
  runs) closes its pane; a note the journal opened is left alone.

## Panes and the active pane

- Not split, the note area is the single page exactly as before (no `split` class, no `.note-pane`, no `setSplit`).
- Split, `.note-area` and `.layout` get `split`; the note area holds two `div.note-pane` (`role="group"`,
  `aria-label` the pane's note) with `div.pane-divider` between them. The left pane's editor and the right pane's
  editor keep their place in the markup, so making the other pane active mounts nothing again.
- `Main`'s open-note fields (`openName`, `openSensitive`, `journalNote`, `editor`, `trail`, `editorGeneration`,
  `outline`, `openBodyEmpty`) always describe the active pane; the `other*` fields hold the other one, and
  `SwapPanes` exchanges them. `LeftEditor`/`RightEditor` route each pane's `@ref` to `editor` or `otherEditor`.
- A `pointerdown` or `focusin` in a pane makes it active (`ActivatePane`; nothing happens while a question is open
  or an action runs). The active pane has the class `active`, `aria-current="true"` and a 2px `--accent-strong` top border (the plain `--accent` is kept out of `app.css`).
- Only the active pane renders the panels above and below its editor (breadcrumb, toolbar and rename field,
  sources, subpages, history, person, item and links panels, as before). The outline, More actions (the pill is only
  in the active pane's header, job 1130), Back/Forward (one `NoteTrail` per pane; `CanGoBack` reads the active one)
  and Mod+S follow the active pane; each editor saves only its own note.
- Every open (sidebar, switcher, palette, link, Back/Forward, Today) goes into the active pane. A note never shows
  in both panes: opening the other pane's note makes that pane active (`RequestOpen` and `ShowNote`).
- Opening a page (Journal, Decisions, Settings and the rest) hides the whole note area; closing it shows the same
  two notes, the same active pane and the same divider.
- Focus mode while split keeps both panes and hides the strip and both sidebars; `.layout.focus.split >
  .current-region` is not capped at 72ch.
- After a rename or move of the active pane's note, the other pane reads its note again when it has no unsaved
  text, since the link rewrite may have changed it.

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

- `settings.json` holds `"split":{"left":"<name>","right":"<name>","divider":N}` (`SplitLayout` in Core,
  `SettingsStore.ReadSplit`/`SaveSplit`; every other property kept, null removes it). `SaveSplit` refuses an empty
  name or the same note twice (names compared ignoring case). `ReadSplit` gives null for a missing or malformed
  split and the default divider 50 for one out of bounds or not a whole number.
- `SplitWatch` (renders nothing) runs after each render of `Main` and calls `Main.SaveSplitAsync` once whenever the
  split shown (`CurrentSplit()`) differs from the one the last save settled (`splitSettled`): split opened, a pane's
  note changed, a rename or move of a shown note, the divider moved (once at the end of a drag), a pane closed
  (saves null). `SaveSplitAsync` writes through `DesktopActions.SetSplit` (no refresh) and writes again when the
  split changed meanwhile. A refused or failed save shows red `Can't save the split view.` in the status bar and
  keeps the split for the session; the next change tries again.
- At start (`TakeSplit`, once the first snapshot is there and before today's start note is offered,
  `DesktopState.SplitSetting`, which never throws): both notes exist (`Snapshot.Notes` or `Snapshot.Sensitive`)
  → the split comes back with the left pane active and the saved divider, and the start note is not opened; one
  exists → it opens as the single page and the saved split becomes null; neither → the start is the same as
  without a saved split (the stale value stays in the file).

## Known limits

- A drop or paste into the inactive pane without a press first acts on the active note.
- Closing a pane mounts the other pane's editor again (its text is saved first); a sensitive survivor is read
  again.
- A save that runs into another action gets `Busy` and shows the red line; the next change saves again.
