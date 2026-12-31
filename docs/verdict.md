# Send an open question to Verdict

Job 1136. An open question (`?d`) that needs other people can be sent to the app Verdict, where it becomes a draft;
Context then shows how it stands there. Both apps are on the same computer and only exchange files, so Verdict need not
be running. Desktop only: the command line has nothing of it. Bringing a decision back into the note is a job of its own
(record 752); until then a question decided in Verdict stays `?d` and can be decided by hand.

The code: `VerdictIntake.cs` (the file sent), `VerdictStatus.cs` (what Verdict says, and `VerdictStanding`, the rule over
all of it) and `VerdictSent.cs` (the last sends) in Core; `DesktopState.VerdictFolder`, `VerdictStandings` and
`VerdictStandingOf`, `DesktopActions.SendQuestion`, `VerdictWatcher.cs` and `VerdictLine.razor` in the desktop app.
`Program.cs` sets the folder, `<ApplicationData>/Verdict`; `null` leaves the feature out. Tests always pass a folder in
their own temp folder, never the real one.

## What is sent

`<Verdict>/intake/context-<key>.json`, exactly
`{"version":1,"question","note","questionKey","options":[{"title","pros":[],"cons":[]}]}`. `<key>` is the marker's full
token (`ab12-1234`), also when the row shows `1234`; `note` is the note's shown title, never its folder path. Every text
is cleaned to one line, and a link in it to a private or sealed note becomes `[[private note]]`. Nothing else leaves
Context.

Verdict deletes a file it took, and silently deletes one it can't use. So `VerdictIntake.Build` checks Verdict's limits
first and refuses the whole question, never sending a part: 65536 bytes, 10 options, 20 pros and 20 cons per option of
1 to 500 characters, no blank question or option title, a note title of 1 to 255 characters. A question whose options
Context itself cut (`DecisionOptions.More`) is refused too.

`DesktopActions.SendQuestion` makes every check on the note as it is on disk now, whatever the page showed. It refuses,
each time with its own fixed text, when the note is sealed, `#private` or under a private note (record 751, with the rule
of record 744: a note above it that can't be read counts as private), changed, gone or unreadable, when the question is
no longer open, and when Verdict already has it. The note is never changed.

The file is first written as `context-<key>.tmp` (owner only), then moved without overwriting. Verdict's folder and
`intake` must exist and be real folders that only the owner can open; Context creates no folder and changes no mode.
Its own intake file (and that `.tmp`) is all it ever writes, renames or deletes in Verdict's folders.

`<root>/verdict-sent.json` keeps the last send of each question: the key, the time and the ids of the requests that had
a status then. It is written before the intake file and put back when that fails; at most 500 questions and 256 KiB, a
save drops the oldest. A file that can't be read refuses the send and is left as it is; the status is then shown without
it. It is in the [backup](backup.md).

## The status

Verdict writes `<Verdict>/context-status/<request>.json` and never deletes one, so a question can have several; they
match on `questionKey` only. The files are untrusted: over 4096 bytes, not a regular file, not strictly of the format or
not named like their `request` means skipped, and only the 1000 written last are read. No text of a file is shown, only
Context's fixed words, the counts and the deadline's day. Reading never throws and never writes.

`VerdictStanding.Of` takes the first that applies (the intake file is looked for before the statuses are read, since
Verdict writes the status before it deletes the file):

| What there is | Shown (`DesktopText.VerdictStatusText`) | Decide here | Send |
|---|---|---|---|
| a request that is open | `Open in Verdict: 1 of 3 verdicts, due 2026-11-05` | no | no |
| a draft | `Draft in Verdict, not sent to anyone yet` | no | no |
| the intake file | `Sent, waiting for Verdict` | no | no |
| a decided or superseded request | `Decided in Verdict` | yes | no |
| else the newest request the last send didn't know | `Undecided`, `Withdrawn` or `Discarded in Verdict` | yes | yes |
| else a send less than 10 minutes ago | `Sent, waiting for Verdict` | no | no |
| else an older send | `No status from Verdict. Check its drafts before sending again.` | yes | yes |
| else | nothing | yes | yes |

`VerdictLine` shows this and the button `Send to Verdict` on the question's page and in the row of each numbered
question on the Decisions page, with a refusal in red beside it. When the reload right after a refused send has no row
for the question (it was decided meanwhile, for example), the refusal shows above the list with the question's number; a
refusal shown in its row does not move up there when a later change takes the row away. After a send with the keyboard
the focus goes to the status, since the button is gone. While Verdict has the question, the page's choice, `Decide` and
`No longer needed` are off and a line says what to do in Verdict first; `DecideQuestion` checks again right before it
writes. `Add option` still works, with `Verdict doesn't get options added now.` Changing `?d` to `!d` by hand in the
editor is not blocked.

`VerdictWatcher` watches `intake` and `context-status` and refreshes the state when a `.json` there changes; a timer
looks for folders that appear later. The page keeps the choice and what was typed when only the status changes.

## Limit

The key holds only the marker's prefix. When two data folders have the same prefix (a clash, see Open questions in
[tags.md](tags.md)), their questions with the same number have the same key, so one shows the other's status and can't
be sent while Verdict has the other.
