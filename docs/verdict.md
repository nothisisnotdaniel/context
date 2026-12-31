# Questions and decisions between Context and Verdict

Jobs 1136 and 1138. An open question (`?d`) that needs other people can be sent to the app Verdict, where it becomes a
draft; Context then shows how it stands there. Both apps are on the same computer and only exchange files, so Verdict
need not be running. Desktop only: the command line has nothing of it. What was decided comes back into the note after a
click (see "Decisions that come back"); until then the question stays `?d` and can also be decided by hand.

The code of the sending side: `VerdictIntake.cs` (the file sent), `VerdictStatus.cs` (what Verdict says, and
`VerdictStanding`, the rule over all of it) and `VerdictSent.cs` (the last sends) in Core; `DesktopState.VerdictFolder`,
`VerdictStandings` and `VerdictStandingOf`, `DesktopActions.SendQuestion`, `VerdictWatcher.cs` and `VerdictLine.razor`
in the desktop app. `Program.cs` sets the folder, `<ApplicationData>/Verdict`; `null` leaves the feature out. Tests
always pass a folder in their own temp folder, never the real one.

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
each time with its own fixed text, when the note is sealed, `#private` or under a private note (record 751, with the
rule of record 744: a note above it that can't be read counts as private), changed, gone or unreadable, when the
question is no longer open, and when Verdict already has it. The note is never changed.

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

`VerdictWatcher` watches `intake`, `context-status` and `context-decisions` and refreshes the state when a `.json` there
changes; a timer looks for folders that appear later. The page keeps the choice and what was typed when only the status
changes.

## Decisions that come back

Job 1138, record 752. Verdict writes each decision as a file into `<Verdict>/context-decisions`; Context offers it and
changes a note only after the user confirmed the exact text. No released Verdict app writes that folder yet: until one
does, nothing arrives.

The code: `VerdictDecision.cs` (the strict read), `VerdictNames.cs` (the deciders' names), `VerdictArrivals.cs` (which
decisions to offer, and for which paragraph), `VerdictDecisionText.cs` (the paragraph), `VerdictEdit.cs` (the change to
the note's text) and `VerdictTaken.cs` (what was taken or dismissed) in Core; `DesktopState.VerdictDecisions`,
`DesktopActions.PrepareVerdictDecision`, `TakeVerdictDecision` and `DismissVerdictDecision`, and `VerdictOffers.razor`
in the desktop app.

### The files

`<request>.json` for the first round, `<request>@<round>.json` from the second one. The files are untrusted and never
written, renamed or deleted. A linked `context-decisions` is refused as a whole. A file is refused when it is not a
regular file, over 1 MiB, damaged (also when nothing visible is left of its question or answer), of another version than
1, not named like its `id` and `round`, or dated more than a day ahead, as it would count as the newest for good. So is
a decision that names a question which is in no note, was never sent from here and is not in the record; it then counts
for nothing, whatever it supersedes. Only the 1000 files written last and 32 MiB in all are read.
The page shows the refused ones as one line with a count and fixed reasons, never a text of a file. Reading never
throws.

A decider's name comes from `peers.json` (at most 1 MiB, only cards whose check fits). For an id that is no peer's, a
decision that was asked in Context takes the asker's own name from `settings.json` (at most 64 KiB). Without a usable
name the id is shown, one over 9 characters as its first 4, `..` and its last 4.

### What is offered

`VerdictArrivals` groups the decisions of one question, and of one chain of rounds and `supersedes`. A decision that
names a question belongs to that question only, so a chain never joins two of them; one that names none belongs to the
question of its chain. Of each group only the newest is offered, and only while it was neither taken nor dismissed and
has another answer than the one taken:

| Kind | When | Can be written |
|---|---|---|
| `Answer` | the question is open and its text is the one that was decided | yes, `?d` becomes `!d` |
| `Replace` | an earlier decision was taken and its paragraph is as Context wrote it | yes, under the same number |
| `New` | it started in Verdict | yes, into the note `Decisions` |
| `Changed` | the question's text, cleaned as it is sent, is another one | no; the reason says to decide by hand |
| `Removed` | the question or the earlier paragraph is in no note any more | no; the reason says to write it by hand |
| `DecidedHere` | the question was decided by hand | no |
| `Edited` | the paragraph taken earlier was edited since | no |

`VerdictOffers` shows them in the section `From Verdict`: all of them above the open questions of the Decisions page,
and its own on a question's page. Each has `Dismiss`, which only writes Context's own record; a later decision is
offered again. `Bring into note…` opens a question with the note's name and the whole paragraph.

When the index or a note can't be read, `VerdictInbox.Unreadable` is set and the section shows only the red line `Can't
read the decisions from Verdict.` until a later read works. Why nothing was written stays in red until the offers change
or another button is used; the question's page keeps it also when the question is gone (`OnProblem`). After the dialog
or `Dismiss` the focus goes back to the offer's button, or to the next offer when this one is gone; after the last one
it goes to a hidden line, `No more decisions from Verdict.`

### What is written

One line: `!d ab12-42 <question><sep><answer>. Decided by Ana (because cheap to run), Ben, Cem (for Postgres, because
known) on 2026-12-30. Verdict request Zk3x_9aQ, round 2.` The question of a note stays as the note has it. Everything
that comes from Verdict goes through `VerdictDecisionText.Inert`: control and invisible characters are replaced, and
characters that could start a tag, person, link, marker, attribute, URL, HTML or formatting become ones that look alike
(`＃`, `＠`, `(`). Round brackets in a name, an option or a reason become `‹` and `›`, so that none of them can look like
the next decider; a comma in a name becomes `‚`, since commas part the deciders. As a second guard `CreatesNothing`
compares what the app's parsers find in the edited note with what they find when each text is a plain word; a difference
refuses the write. An answer and a question that started in Verdict are cut at 500 characters, a reason at 200 and a
name at 100, each with `…`; after 20 deciders comes `and <n> more`.

The note `Decisions` is a plain note, made with `# Decisions` when missing. A new entry goes to its end with the next
number; the number is reserved when the question opens, so Cancel leaves a gap. A sealed note of that name, or one that
ends in an open code block, refuses the write.

`TakeVerdictDecision` reads the file, the record and the note again and writes nothing when one of them is not as it was
shown. The old text is kept as a history version, and every byte outside the paragraph stays.

`<root>/verdict-decisions.json` (owner only) records what was taken or dismissed: ids, numbers, times and hashes, no
text; at most 1000 decisions and 1 MiB, a save drops the oldest. While it can't be read nothing can be taken or
dismissed, and it is left as it is. It is written after the note. When that fails, the next read knows the paragraph by
the request at its end, also when the record still has the decision it replaced, and doesn't offer the decision again.
It is in the [backup](backup.md).

## Limit

The key holds only the marker's prefix. When two data folders have the same prefix (a clash, see Open questions in
[tags.md](tags.md)), their questions with the same number have the same key, so one shows the other's status and can't
be sent while Verdict has the other.
