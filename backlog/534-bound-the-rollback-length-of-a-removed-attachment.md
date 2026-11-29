# 534 Bound the rollback length of a removed attachment

As someone whose note delete is refused and rolled back, I want the restored attachment to stay within the length the delete verified, so that a file another program grows in the meantime can't make the rollback read and write past the entry's limit.

Category: security
Severity: low

## What

- In `JournalDirectory.Edit.cs` (`Finish`, about line 596), right after `removedLength` is read, refuse a hashed entry that has grown past its read limit: `if (expected.Hash is not null && removedLength > expected.Limit) throw Ineligible();`. It throws before `RemoveAt`, so the undo moves the whole staged file back. Don't clamp with `Math.Min`, which would restore only the first part of the file.
- Correct the comment at about lines 571-574 so it no longer claims more than the code guarantees between `VerifyOriginal()` and the length read.
- Add a test, through a hook between the two calls, that grows a verified entry past its limit and checks that the delete is refused and the file is restored whole.

## Why

The held handle shares writes on Windows and holds no lock on Unix, so another local writer can grow a verified entry between `VerifyOriginal()` and the length read. A rollback can then restore a copy larger than the entry's read limit. No bytes are lost (the digest mismatch marks the copy as changed), but disk and I/O grow without a bound, and the comment overstates the guarantee.

## Notes

Nit 1 of the collaborator's review of PR #7 on `8a5ead3`, confirmed by our round-9 security review (`factory/prs/Context-7/round-9/review-security.md`). Related: #531, #532, #533.
