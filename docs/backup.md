# Backup

Job 1079. `Back up now` in Settings writes one ZIP of the open graph's data folder into a folder the user chose outside
it. Core does the work (`src/Context.Core/GraphBackup.cs`, `System.IO.Compression`). The ZIP is not protected: plain notes
can be read in it. `Restore from backup` (job 1088) unpacks such a ZIP into a new graph, see [Restore](#restore). There
is no schedule and no CLI command, and nothing deletes an old backup.

## What goes in

Every regular file under the data folder's real path, dot folders included (`.attachments/`, `.history/`,
`.templates/`, `.themes/`), whatever its type. Each file is copied byte for byte; entry names are relative paths with
`/`. Sealed notes (`.ctxs`) are copied as they are: nothing opens them and the key store is not asked.
`verdict-sent.json` and `verdict-decisions.json`, the records of the questions sent to Verdict and of the decisions taken
from it (jobs 1136 and 1138, [verdict.md](verdict.md)), go in. `habits.json`, the habits and their daily ticks
(job 1182, [habits.md](habits.md)), goes in too. Left out
(`GraphBackup.IsExcluded`, names compared ignoring case):

- in the root: `calendar-link.txt` and `calendar-link.ics` (the link is a bearer secret), `context.db` and
  `context.db-*` (made again), `graphs.json`, `.todos.lock`, `.ai-costs.lock` (job 1094; the cost log
  `ai-costs.jsonl` itself goes in), and the folders `.desktop/`, `.logs/` and `.tmp/`;
- in the root also `decision-numbers.json` (job 1110): an old counter would look valid after a restore and give numbers
  twice. Without it the restored graph takes a new decision prefix and keeps the old one as an earlier one (see Open
  questions in `docs/tags.md`);
- `.migrations/todo-logseq-backup/`: old plain note copies. The marker files in `.migrations/` go in; without them a
  restored graph would convert its checkboxes again;
- at any level: names that start with `.` and end with `.tmp`, `.tmp.md` or `.reserved` (files of a write in flight,
  the calendar link's included), and `.recovery-*`, which can hold the plain text of a sensitive note and are counted
  in the result;
- links to files and folders: never followed, counted in the result. A FIFO, socket or device is left out too.

**Everything not on this list goes in.** A new file in the data folder that holds a secret, or that must not be
restored, has to be added to `GraphBackup`'s lists, to this list and to `GraphBackupTests` in the same change.

## A folder put back without Context

Context can't notice when a data folder is put back or copied by something else (Finder, Time Machine, file sync): its
old `decision-numbers.json` and `context.db` come along and look valid, so decision numbers given since then can be
given again. Delete both files in that folder before Context starts. Context then takes a new decision prefix; the notes
and the references in them stay as they are.

## Writing

- `GraphBackup.WriteBackup` lists the files (path, size, modified time), writes
  `.context-backup-<guid>.tmp` in the chosen folder through `PrivateFile.OpenNew` (`0600` off Windows), lists the files
  again and moves the ZIP to its final name without overwriting.
- The name is `Context-<graph>-<yyyy-MM-dd>-<HHmm>.zip` in local time; a taken name gets `-2`, `-3` and so on.
- When a file that goes in was added, removed or changed meanwhile, the backup starts over, at most `MaxAttempts` (3)
  times in all. A left-out file may change.
- Each file's real path is read from its open handle and must be the listed one, so a folder swapped for a link after
  the listing leads nowhere: that counts as a change too.
- A file or folder that can't be read ends the backup and is named; there is never a ZIP that silently lacks a file.
- After a failure before the ZIP is complete neither the temporary file nor a ZIP is left. A crash can leave a
  `.context-backup-*.tmp`; nothing removes it.

## Setting

`"backup":{"folder":"<full path>","last":"yyyy-MM-ddTHH:mm:ssZ"}` in the graph's `settings.json`
(`SettingsStore.ReadBackup`, `SaveBackupFolder`, `SaveBackupTime`); `last` is missing before the first backup. Each
write keeps every other property. A broken value is an error until a folder is chosen again.

The folder is checked (`GraphBackup.CheckFolder`) when it is picked and again at each backup: the data folder itself, a
folder inside it or a link into it is refused, and so is a missing one. The remembered folder stays then, so a drive
that is plugged in again works.

## Desktop

- `DesktopActions.SetBackupFolder(folder)` and `BackUpNow()`, both through `Run`, so the backup holds the action gate
  and no other desktop change falls in the middle. The texts are constants there; `BackedUpText` builds the result:
  the number of files and the file name, then only what applies: links left out, recovery files left out, that sealed
  notes need the recovery file (`.pfx`) and its password, and `Can't save settings.json.` when the ZIP is complete but
  its time could not be stored.
- `DesktopState.BackupSetting()` gives a `BackupView` and never throws.
- The *Backup* section of `SettingsPanel.razor` (after *Graphs*) shows the folder, `Last backup: <yyyy-MM-dd HH:mm>` or
  `No backup yet.`, `Back up now` (`button.backup-now`) and, once a folder is remembered or the setting is broken,
  `Change folder` (`button.backup-change`). Without a folder `Back up now` asks for one
  (`IFileDialog.OpenBackupFolder`); cancelling does nothing. While it runs the buttons are disabled and
  `p.backup-running` says `Backing up…`. The result shows in full in `p.backup-result` and in the status bar.
- `BackupGuard` is `Main.HeadingsHeld`: it saves the unsaved text of both panes first; a failed save shows red `Save
  <note> first.` and no backup is made.

## Restore

Job 1088. `Restore from backup` in the same section unpacks a chosen ZIP into a chosen new, empty folder and registers
that folder as a graph. The open graph, its files and the saved choice stay as they are. Core does the work
(`src/Context.Core/GraphRestore.cs`). The ZIP is outside data, whoever made it.

`GraphRestore.Check` reads the whole ZIP and writes nothing. It refuses a folder `GraphRegistry.CheckNewFolder` refuses
(the texts of `Register`, 20 graphs included), one that holds anything (hidden files too), a file that is no ZIP, and a
ZIP without a file to restore. It stops at 10 GB unpacked (`DefaultMaxBytes`; damaged entries count) or when the disk
lacks room. An entry with a problem is named with its reason and never written, whatever the user answers:

- **Name:** empty, absolute, with a drive, an empty, `.` or `..` part (`/` and `\` both separate parts for this check)
  or a control character, or longer than a file system takes: over 4096 characters, or a part over 255 (`MaxNameLength`,
  `MaxPartLength`; a ZIP can hold 65,535 bytes). On Windows also `\ < > : " | ? *`, a part that ends in a dot or space,
  and a device name; off Windows a backup can hold those, so they pass there (`GraphRestoreOptions.WindowsNames`). One
  `/` at the end marks a folder entry; an allowed one is skipped silently.
- **Special:** a link or another non-regular file by its Unix type bits.
- **Excluded:** whatever `GraphBackup.IsExcluded` leaves out, the folders above included. A planted `calendar-link.txt`
  would make Context fetch its address.
- **Duplicate:** it leads to the same file as an earlier entry, or one is the other's folder. Names are compared ignoring
  case when the folder does, and composed (NFC) on macOS. The first is kept.
- **Damaged:** locked with a password, can't be unpacked, another CRC-32 (`Crc32`; .NET doesn't check it) or another
  size than declared. .NET cuts a Deflate entry at its declared size without a word, so a crafted one whose CRC-32 fits
  the cut bytes is restored cut; nothing past the declared size reaches the disk.

Everything else is restored, files of unknown name or type too, with its modified time.

`GraphRestore.RestoreBackup` checks the name, folder, size, room and the ZIP's list again before it writes, and each
entry again while it writes it (`PrivateFile`: `CreateNew`, `0600`, folders `0700`; the picked folder is set to `0700`
too, which the graph list asks for). Once the picked folder is closed it must still be empty, and every folder below it
must be one this restore made: someone else could have put a link into an open folder. When an entry now differs, a
write fails or the disk fills up, it deletes only what it created and nothing is registered; the folder keeps `0700`. A
crash in the middle leaves the files written so far. A case-insensitive disk can take two names for one that the check
keeps apart (for example `ß` and `ss` on a Mac); a ZIP from a case-sensitive disk with such folders then fails as a
write error, and nothing is restored.

`SettingsStore.RemoveFolderPaths` then removes `repositories`, `screenshots` and `backup` from the restored
`settings.json`: they are the old computer's paths. A file that would be over 64 KB with indentation is written without
it; when it is too large even then, the restore fails. An unreadable `settings.json` stays as it is, and the result says
so. Sealed files keep name and bytes and the key store is not asked. The graph is registered last; when that fails the
files stay and the text says to add the folder under *Graphs*.

- `DesktopActions.CheckBackup(zip, folder)` runs outside `Run`, so a save is not refused while a large ZIP is read.
  `RestoreGraph(check, name, confirmed)` goes through `Run` and needs a `Confirmation`. `RestoreOptions` is the test
  seam for the limits, the free space and failures.
- `button.backup-restore` asks for the ZIP (`IFileDialog.OpenBackupFile`), then the folder (`OpenRestoreFolder`);
  cancelling either does nothing. `p.backup-running` says `Checking the backup…`, then `RestoreDialog.razor` shows the
  ZIP, the folder, the number of files, their size, the name field and the problems in a scrolling list, with `Restore`
  or `Restore the rest`. Names go through `DesktopText.OneLine`. A refused name, or the refusal that another change
  is still running, keeps the dialog open and puts the focus back in the field, also when the refusal comes at once
  (before the dialog ever showed `Restoring…`). Enter in the field does nothing on purpose: only the button restores.
- When the user leaves Settings during the check, the status bar shows the refusal, or `RestoreLeftText`, which says to
  open Settings and choose the backup again.
- The name is prefilled with `<graph>-restored` from a backup's file name, else `restored`, with `-2`, `-3` and so on
  when taken (`DesktopActions.RestoredGraphName`).
- The result (`RestoredText`) shows in `p.backup-result` and the status bar: files restored, files left out, emptied
  folder settings, and that sealed notes need the recovery file.
