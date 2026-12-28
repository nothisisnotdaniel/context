# Backup

Job 1079. `Back up now` in Settings writes one ZIP of the open graph's data folder into a folder the user chose outside
it. Core does the work (`src/Context.Core/GraphBackup.cs`, `System.IO.Compression`). The ZIP is not protected: plain notes
can be read in it. There is no restore, no schedule and no CLI command, and nothing deletes an old backup.

## What goes in

Every regular file under the data folder's real path, dot folders included (`.attachments/`, `.history/`,
`.templates/`, `.themes/`), whatever its type. Each file is copied byte for byte; entry names are relative paths with
`/`. Sealed notes (`.ctxs`) are copied as they are: nothing opens them and the key store is not asked. Left out
(`GraphBackup.IsExcluded`, names compared ignoring case):

- in the root: `calendar-link.txt` and `calendar-link.ics` (the link is a bearer secret), `context.db` and
  `context.db-*` (made again), `graphs.json`, `.todos.lock`, and the folders `.desktop/`, `.logs/` and `.tmp/`;
- `.migrations/todo-logseq-backup/`: old plain note copies. The marker files in `.migrations/` go in; without them a
  restored graph would convert its checkboxes again;
- at any level: names that start with `.` and end with `.tmp`, `.tmp.md` or `.reserved` (files of a write in flight,
  the calendar link's included), and `.recovery-*`, which can hold the plain text of a sensitive note and are counted
  in the result;
- links to files and folders: never followed, counted in the result. A FIFO, socket or device is left out too.

**Everything not on this list goes in.** A new file in the data folder that holds a secret, or that must not be
restored, has to be added to `GraphBackup`'s lists, to this list and to `GraphBackupTests` in the same change.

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
