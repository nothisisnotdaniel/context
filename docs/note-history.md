# Note history

Read this before you change note versions, the history panel or `NoteHistory`, `TextDiff` and `WordDiff`.

## Note history

- **Note history** (job 174, `NoteHistory.cs`, `TextDiff.cs`, `WordDiff.cs`, desktop only):
  `NoteHistory(NoteStore, utcNow, agreed?, zone?)` keeps a note `<folder>/<Title>.md`'s versions in
  `<folder>/.history/<Title>/<id>.md` and a sensitive `<Title>.ctxs`'s in
  `<root>/.history/<Title>/<id>~<sealed title>.ctxs` (`<id>` = `yyyyMMdd'T'HHmmssfff'Z'[-n]` from the clock;
  `CreateNew`, `0600`; split at the first `~`, last `.ctxs` stripped). `Keep(notePath, bytes, sealedTitle?)` writes
  nothing when the bytes equal the newest version, then prunes the oldest to at most `MaxVersionsPerNote` (50) and
  `MaxBytesPerNote` (25 MB), never the new one; any failure is `NoteHistoryException`. Prune lists only versions of the
  written kind, so in a folder shared by a plain and a sealed note both caps apply per kind (intended).
- **Thinning by age** (job 1092): once the user agreed, `Prune` uses `PlanByAge` instead of removing the oldest. It is
  the one plan for the preview (`Thinnable()`), the first thinning (`ThinByAge`) and every prune after it, and looks only
  at each unprotected version's id time and length (never its content, no key-store call for sealed ones). By local date
  in the zone given: every version from `today - 7` days on stays, then the newest of each day from `today - 3 months` on,
  then the newest of each week (from Monday). Still over a cap, it removes one version at a time, oldest first, until
  both caps hold: (1) the last 7 days' versions that aren't their day's newest, (2) the daily ones that aren't their
  week's newest, (3) the oldest left. Protected versions count for nothing; the newest version and the one just kept
  always stay. `settings.json` keeps the answer per graph as `"history":{"thinByAge":true|false}`: missing or no boolean
  is not answered, an unreadable file is not agreed and asks nothing. `DesktopState` and `Cli.NumberDecisions` pass
  `SettingsStore.AgreedToThinByAge`, read at each prune, and the zone, so both front ends prune alike.
  `HistoryThinBanner` checks once at start and shows `Old note versions can be thinned out by age: <v> versions in <n>
  notes.` only while not answered and something would go. `Show preview`, or `Thin out by age…` in `HistoryPanel` (only
  while the answer is no), opens Main's `ConfirmDialog` with the rule and `DesktopState.PreviewHistoryThinning()`, one line
  per note (a note whose history can't be read is left out). `DesktopActions.ThinHistory(shown, confirmation)` counts
  again: other counts change nothing and come back as `Changed` for the dialog. Else it stores the answer first (not
  stored: nothing goes), then removes per note, a plain one through its own `NoteFileEdit`; a note that would by now lose
  another number than shown loses nothing and counts as failed. A note that fails is counted
  in `FailedNotes` and doesn't stop the others. `DeclineHistoryThinning` (`Not now`) stores no, but never takes a yes
  back; only `settings.json` itself can.
- **Protected versions** (job 1085): the user can protect up to `MaxProtectedPerNote` (50, per note and kind) versions.
  The mark is in the file name: `<id>!.md`, `<id>!<encoded name>.md` or `<id>!~<sealed title>.ctxs` (never a name: it
  would be readable). `Prune` counts and removes only unprotected versions. A name (`TryCleanName`) is trimmed, at most
  `MaxNameLength` (60) UTF-16 characters, without line breaks, controls or `SafeText.IsInvisible` characters; `EncodeName`
  writes `\ / : * ? " < > | ~ %` as `%XX` (uppercase). A file name that doesn't decode to a valid name and encode back to
  itself is no version. Always build the name of an existing version with `FileName(NoteVersion)`, never from the id.
  Two files of one kind with the same id (a sync copy): the protected one is listed, then the first by name. The other
  is a stray file: a rename, a move or the delete of a plain note leaves it behind, the delete of a sensitive note removes
  it, and marking a note sensitive leaves it and warns (`PlainHistoryLeft`), since it is readable text.
  `ProtectVersion`/`UnprotectVersion` rename the file once, never over another, plain ones through
  `NoteFileEdit.Relocate`; removing a protection deletes nothing, the next `Keep` applies the caps. So
  `BoundedPlainVersions` is only a read bound (100 versions, 25 MB + 50 x 8 MB). `KeepSealedCopy` keeps the protection and
  drops the name. A conversion, rename or move removes the note's `.location` records (and those of subpages that move
  along) that lead nowhere, because their path can hold a version's name. A record is found by the note's name when the
  failed rename ran, so it has to go before the note gets another name. `DesktopActions.ProtectVersion`/`UnprotectVersion`
  need an open sensitive note, make no key-store call and refuse a name for it. An older Context ignores protected
  files: it neither lists, moves nor prunes them.
- **Reading and writing versions**:
  `Versions`/`TryRead` never
  follow a link or reparse point and list only regular files with a valid name (newest first, `NoteVersion`).
  History uses the exact stored file stem, including a final space before the extension of a legacy note.
  A conversion holds the files it creates and their parent directories until it either commits or rolls back.
  `NoteStore.SaveIfUnchanged(..., history)` keeps the previous bytes after the version check, before the move; only
  `DesktopActions.SaveNote`, `DesktopActions.CleanOldEscapes` (job 970, through the same save) and the link rewrites
  of `DesktopActions.RenameNote` (job 206, always a version, no `KeptWithin` gap) pass one, and (job 351) every decision-numbering write after a write that was not a save
  (`DecisionNumbering.NumberWritten`, desktop and CLI) and a `TriageAppend` that numbers; plain capture, day's end,
  briefing, import and other CLI writes keep none. So the CLI also creates `.history/` (the todo marker conversion
  and, job 351, a decision numbering), which a backup or sync of the root picks up. `Rename`/`Move`
  move `.history/<Title>/` along (never over an existing one; moved back when the note move fails); only `DeleteNote`
  passes `removeHistory: true` to `Delete`/`DeleteSensitive`. Each removes both kinds of versions in the shared
  folder unless a note of the other kind with the same stem owns them (a stem that differs only in case counts where
  the notes folder ignores case, `NoteStore.NameIgnoresCase`: job 876, the probe flips a letter of that case-variant
  name inside the notes folder, so the folder's own rule counts and not its parent's; it runs at most once per
  check and answers "ignores case" when it can't tell); a sensitive delete whose former plain
  versions can't go returns Done/`PlainHistoryLeft` (`DeletedPlainHistoryLeftText`), never a plain Done.
  `List()` drops top-level dot-files. Sensitive: a save
  copies the old sealed file byte for byte (zero `Agree`); a rename seals the new file, moves the history (a clash
  removes the new file: Refused `Exists`), then `DeleteSensitive`. `MarkSensitive` seals each plain version (public
  keys only) before the note. It verifies the sealed copies through plaintext removal. An incomplete
  rollback verifies the original data from the first staged write and keeps sealed copies needed for recovery.
  A delete refuses a read file that grew past its read limit after its check, before anything is removed, and
  shows `AttachmentChangedDeleteText` for an attachment; unread attachments stay unbounded on rollback.
  Save, Rename and Move check
  the published pages, kept versions and linked files through retirement, including those carried by a subpage.
  A recovery snapshot uses the exact note's history key in its filename. If a version or image directory is
  unavailable, the snapshot can be kept at the bound store root. Unresolved recovery files keep the note at
  its original location. Rollback refreshes the open editor after temporary directories have been removed.
  Move checks attachment ownership against current notes and kept versions.
  A missing relative image can move unchanged when it also stays missing at the destination.
  If rollback retains an ordinary destination note or version, its source owner's private location record
  identifies the publication by its relative path, parent, file identity and content hash on later conversion.
  Done/`PlainHistoryLeft` shows a red status-bar warning with the verified folder and readable recovery paths.
  A recovery warning stays until the user closes it (job 1148, [decision 756](decisions/756-recovery-warnings-stay-until-closed.md)),
  and Context never deletes a recovery file by itself. Its disclosure `Recovery paths` has selectable paths, each
  labelled `Recovery path <n> of <count>`. A path that is not one plain line shows as a JSON string (`RecoveryPathList.Coded`)
  with help on how to read it: hidden and direction characters are `\n` or `\uXXXX` codes, `ü`, `'` and `&` stay readable.
  `ActionResult` keeps three lists: `RecoveryFiles` (verified), `ChangedFiles` (those of them that hold later bytes: the
  sentence names them, or points to the mark `may differ from the original` for a coded path, and says to compare
  before deleting) and `NotCheckedFiles` (the check could not be done: marked `not checked` in the list, never called
  recovered or readable). A file that was checked and holds something else is in none of them. A recovery file found
  on disk is read up to 64 MB (`JournalDirectory.Edit.MaxCheckedRecoveryBytes`); a larger one is listed as `not checked`
  without being read, and the operation that found it still refuses. Copies the running rollback wrote itself have no
  such limit.
  Remaining gap in `NoteHistory.Remove`: it checks who owns the name right before it deletes the versions, but no
  file system offers "delete unless a new owner exists". If another program or a sync creates a note of the same kind
  and stem in the moment between that check and the last delete, the versions it gets in that moment can be deleted
  too; its text is never touched. Moving the versions aside first would close the gap, but an interruption would then
  leave them hidden from their note, so it is not done.
  The user can secure plaintext files
  and keep the `.ctxs` files. During reversible version removal an empty `.<id>.reserved` file keeps that ID
  occupied for other editors until the operation finishes. `MakePlain` (question ends `Its history,
  protected versions included, will be removed.`) removes the sealed ones. `DesktopState.History(name)`
  (`HistoryView`) and `ReadVersion(name, id)` (a sealed version only while the note is open, one `Agree` with its
  `<sealed title>` as AAD) read only.
  `TextDiff.Lines(old, current)` is a Myers line diff (`\n` split, trailing `\r` dropped) bounded at
  `MaxChangedLines` (1000, else `TooDifferent`). `WordDiff.Pieces(lines)` (job 1172) cuts its changed lines into changed
  and unchanged pieces, or gives null for a line without marks. In each run of changed lines the i-th removed line is
  compared with the i-th added one; leftover lines get no marks. A word is a run of letters and digits, a run of
  whitespace, or any other text element on its own; a text element is never cut. A pair gets no marks when less than
  half of its characters (whitespace left out) is in common, when a line has over 10,000 characters (`MaxLineLength`) or
  when over 1,000 words changed (`MaxChangedWords`). One comparison compares at most 200,000 characters by word
  (`MaxComparedLength`, both lines of every compared pair, marked or not); from the first pair that would pass that, no
  further pair is marked. Nothing on the page says so. `HistoryPanel` (the `History` menu item, a `menuitemcheckbox`,
  under `NoteEditor`) lists versions in local `yyyy-MM-dd HH:mm:ss` and the chosen one's diff (`-` red, `+` accent,
  unchanged grey) under the heading `Changes from <time> to the saved text`, which also stands above `Too many changes
  to show.`; changed words are `<del class="diff-word">` (crossed out) and `<ins class="diff-word">` (underlined), on a
  tint of 5% so the text keeps 4.5:1 in every built-in theme, and long lines wrap;
  a protected row adds `Protected` or `Protected: <name>`, and the chosen version has `Name (optional)` (plain notes only)
  with `Protect this version`, or `Remove protection`; the panel then reloads and the version stays chosen;
  `Restore this version` asks in `ConfirmDialog` (`Restore <name> to the version from <time>? The current text is kept
  as a version.`, dirty editor `Save <name> first.`) and `DesktopActions.RestoreVersion` saves through `SaveNote`, then
  the editor reloads (`NoteEditor.ShowSavedAsync`) with accent `Restored <name> to <time>.` Plain Restore uses the chosen
  ID and stored bytes, including its BOM and line endings. Known limits (README): the
  old title of a renamed sensitive note stays in its version file names; ~130-character file names can hit the Windows
  path limit; a broken `.history` blocks saves at that level until the user removes it.
