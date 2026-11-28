# 531 Rename through the open handle on Windows

As someone whose notes folder another program can change while I edit, I want the editor to move only the file it checked so that a swapped file is never moved in its place.

Category: security

## What

- On Windows, `JournalDirectory.RenameNew` (`src/Context.Desktop/JournalDirectory.Mutations.cs`) moves an entry by path: it resolves both folders with `GetFinalPathNameByHandle`, appends the leaf names and calls `File.Move` or `Directory.Move`. Linux and macOS rename relative to the open folder handles (`renameat2`, `renameatx_np`).
- Rename through the identity-checked handle instead: open the entry under its folder handle with delete access, check its identity, then call `SetFileInformationByHandle` with `FileRenameInfo` (no replace) naming the target folder, so the object that was checked is the object that moves.
- Keep the no-overwrite behaviour and the current refusals. A regression test swaps the entry between the identity check and the move and checks that the swapped file stays where it was.

## Why

Today the callers check the moved entry's identity afterwards, so a file swapped in between the check and the move is caught only after it has moved. Renaming through the handle prevents the swap instead of detecting it.

## Notes

Nit 4 of the PR #7 review (round 1, branch `editor-file-safety`), left as a follow-up there. Builds on the editor file layer from that PR (`JournalDirectory`, `WindowsOpenAt`, `SetFileInformationByHandle` already used for `FileDispositionInfo` in `RemoveAt`).
