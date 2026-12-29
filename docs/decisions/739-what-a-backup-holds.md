# 739 What a backup holds

Status: done (backlog item #482, job 1079)
From: Context #482, 2026-12-28

## Context

A graph's data folder holds the calendar link, which works like a password, and sealed notes whose key never leaves the computer's key store. A backup ZIP may end up in places the user doesn't control.

## Decision

A backup leaves out the calendar link; the user pastes it again after a restore. Sealed notes go into the backup as they are and stay sealed.

A backup also leaves out `.migrations/todo-logseq-backup/` and `.recovery-*`, which can hold the plain text of notes that are sealed now. The ZIP itself is not protected: every other note, `#private` ones included, is in it as plain text.

On another computer, or when the key is lost, restored sealed notes open only with the recovery file (`.pfx`) and its password. Context says so after a backup and after a restore that holds sealed notes. The full list of what stays out is in [backup.md](../backup.md).
