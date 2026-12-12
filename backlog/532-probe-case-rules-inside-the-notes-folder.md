# 532 Probe case rules inside the notes folder

As someone who keeps notes in a folder with its own case setting, I want note history to be kept or deleted by the rules of that folder so that deleting one note never removes another note's versions or leaves readable ones behind.

Category: security

## What

- `NoteStore.FolderIgnoresCase(level)` (used by `NoteHistory.IsOtherOwner`) flips a letter in the name of `level` itself, so it tests the folder above the notes folder. Probe inside `level` instead: flip a letter of an existing child (the note's own leaf, or `.history`) and compare it with the original through `DefaultSameEntry`.
- Compute the probe once per `HasSameStemNote` / `RequirePlainOwner` call, lazily, instead of once for every name that matches only by case.
- Add a short comment at the first ownership check in `NoteHistory.Remove` saying that the re-check before the delete loop is intended.
- A test covers a notes folder whose case rule differs from its parent's where the platform allows it (Windows `fsutil file setCaseSensitiveInfo`), and returns early elsewhere.

## Why

Windows and Linux (ext4/f2fs casefold) set case rules per folder. When the notes folder and its parent differ, a case-variant note is taken for the wrong owner: deleting `Plan.ctxs` can leave its plain versions readable, or deleting `plan.md` can remove the sealed versions of `Plan.ctxs`.

## Notes

Nits 1–3 of the PR #7 review (round 5, branch `editor-file-safety`), left as a follow-up there. Builds on the case-variant owner rule from that PR (`IsOtherOwner`, `FolderIgnoresCase`).
