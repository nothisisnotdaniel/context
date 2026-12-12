# 533 Recovery bar follow-ups from the PR #7 review

As someone who has just seen a red recovery warning, I want it to stay until I have dealt with it and to be announced and readable so that I can copy the paths I need before anything replaces it.

Category: ux

## What

- **Keep the warning:** a recovery warning stays until it is dismissed or replaced by another recovery warning. A later ordinary or empty status message no longer clears it or its paths (`StatusBar.Set`, `Main.ShowStatus`, `NoteEditor` status). Add a dismiss control.
- **Layout:** put the layout and the status bar in one flex or grid column, so the layout takes the remaining height instead of reserving a fixed `padding-bottom: 50vh` while the recovery bar shows.
- **Announce it:** keep one persistent `role="status"` live region in `StatusBarView.razor`, so a recovery warning that appears is announced by screen readers.
- **JSON-string paths:** explain how to decode a path shown as a JSON string, and use a relaxed encoder that keeps non-ASCII letters, `'` and `&` readable but still escapes control and direction characters (`RecoveryPaths.razor`).
- **Failed capture:** when the delete selection can't be captured for a plain note, show the error at once in `AskDelete`, with what to do next, instead of opening the confirm dialog and refusing on confirm. A null selection is also the normal path for a sensitive note, so this needs its own flag.
- **Remove race:** close the window in `NoteHistory.Remove` between the ownership re-check and the deletes (for example, rename the stem folder to a staging name before checking and deleting), or document the limit.
- **Real file-system test:** next to the hook in `SensitiveFlowTests.MarkSensitive_PlainVersionsLeft_RedStatus`, keep a case that makes a plain version really unremovable, using `FileHold` where it blocks.

- **Name the changed copy:** when a recovered file may differ from the original, say which listed file is the changed one (when its path is literal) and tell the user to compare them before deleting one (`DesktopActions.RecoveryLocationText`).
- **Cap hand-placed recovery files:** `ReadableRecovery` hashes a `.recovery-*` file in full, twice, with no upper cap. Cap it at a generous ceiling and list larger files under Recovery paths without hashing them.
- **Report a refused snapshot:** in `KeepSnapshot`'s "folder unavailable" case, a copy that `CanReopen` refused can stay in `.attachments` unreported. Report it under Recovery paths.

## Why

The collaborator's reviews of PR #7 found these. A recovery warning that a later message silently replaces, or that a screen reader never announces, can lose the only pointer to a user's recovered files.

## Notes

Nits 1, 4, 6, 7, 9, 13 and 18 of the collaborator's review of PR #7 (on 64beff3, branch `editor-file-safety`), left as follow-ups there, plus the round-8 nits of our own review. Related: #530 (spaces in recovery warnings), #531, #532.
