# Journal

Read this before you change the journal page, `Journal` in Core or the journal's bound files.

## Journal

**Journal (job 476, backlog #476):** palette `/journal` (argument ignored), or the top bar's Journal button
(`button.journal-page-open`, job 703, the same `ShowJournal`), shows `JournalPanel`
(`section.page.journal-panel`, `Page.Journal`, `main.current-region.journal-region`) over the current page (in a split
view only in the active pane, and the watcher follows that pane's scrolling, [split-view.md](split-view.md));
Close (and any other page, tag, find, decisions, similar or review) returns to the page it was opened over
(`journalReturn`). It lists the days with content, newest first from today: per day an `h3` `yyyy-MM-dd`, the
daily note's button `button.journal-open` named after the note (`aria-label` `Open <name>`), its body
(`div.journal-body`, without a first `# <name>` line, `SafeText.Clean`ed), `button.journal-meeting` per meeting
note (a dated note in a subfolder, a dated note matching an appointment, or a dated note tagged `#meeting`) and
`button.journal-appointment` per appointment (time and one-line title, lighter dashed style, `title`
`Open the appointment page`; a click opens the appointment page; hovered or pressed it stays transparent). Note
names go through `DesktopText.NoteName`, appointment titles through `DesktopText.OneLine` as in the other panels.
Core's `Journal` (`Journal.cs`) reads 14 days per `ReadBatch()` back to the oldest dated note or calendar
occurrence (`CalendarStore.Oldest`, Outlook's `IOutlookSource.Oldest`); calendar and Outlook history is clamped
to `Journal.CalendarYears` (10) years before today, and before that only days with a dated note are read, so
an event at year 1 can't make the journal step through every empty day. IO and access errors leave a note out,
and `JournalPanel` turns any other exception (opening or a batch) into the red `The journal could not be loaded.
Close and reopen the journal to try again.` (`LoadFailedText`, `RetryText`), keeping the shown days. While more
days may come, the bottom shows a grey `Loading…`. `wwwroot/journal.js` (`ContextJournal.watch/stop`, an
`IntersectionObserver` on `div.journal-bottom`) calls `EditorInterop.OnJournalBottom` for the next batch; after
`JournalPanel.EmptyBatchesBeforePause` (4) batches in a row without an entry the panel stops watching and shows
a grey `8 empty weeks skipped.` (`SkippedText`) and `button.journal-more` `Show older days` instead, which loads
on; the click's batches move the focus to the first day they bring (its `h3`, `tabindex=-1`), to the new button
when they pause again, or to Close when the journal ends or fails first.
Back or Forward to the Journal (job 1150) first loads every batch back to the oldest day it had shown (`JournalState`,
kept in memory only), without pausing at empty stretches, and stops when the journal ends or fails; only then does it
scroll to its place and watch the bottom again.
`DesktopState.OpenJournal` binds `JournalFiles` (the notes, `calendar/` and feed cache directories, each a
`JournalDirectory` held for the journal's life) so every read comes from the directories the journal opened; a
click opens the note in the Journal's pane, a click with Cmd (Ctrl outside macOS) in the other pane while the Journal
stays, through `JournalNoteLink` (bound again on open; `Can't read <name>.` in the journal when that
fails), and the editor, history, links, rename, move and delete then use that link's `NoteReference`
(`Main.StoredTarget`).
The folder listing (`JournalDirectory.Listing.RecordEntry`, also behind the `NoteFileEdit` listing) leaves out a file
with a Windows device name such as `con.md` or `con.ics` (`DeviceNames.IsDevicePath`, job 895), as `NoteStore` does.
Outlook in the journal needs consent read from the bound settings file
(`JournalDirectory.ReadOutlook`, `SettingsStore.ReadOutlook(FileStream)`); turning Outlook off
(`DesktopState.ForgetOutlook`) also stops an open journal's queued and later Outlook reads (`OutlookReadKind.Off`).
A journal history read shares the one in-flight Outlook tracker (job 949): while another tracked Outlook call
runs, it gives `TimedOut` at once and asks Outlook nothing.
