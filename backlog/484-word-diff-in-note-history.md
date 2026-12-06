# 484 Word diff in note history

As someone comparing two versions of a note, I want the changed words marked inside a line, so that a small edit in a long paragraph is easy to spot.

Category: ux

## What

The History panel's diff marks the changed words inside each changed line pair (removed red, added accent, also marked by more than colour), on top of today's line diff, with a bound like `MaxChangedLines` after which it falls back to the line diff.

## Why

Context's line diff shows a whole paragraph as changed for one word. assistant has a word diff.

## Notes

Idea from Creacility/assistant PLAN.md (compared on 2026-11-22).

Backlog grooming 2026-12-06: #214 was merged into this item. Its story follows; do both.

### 214 Say which versions the history diff compares

As a Context user, I want the history panel to say which version its diff compares with what, so that I know what I would get back before I restore.

Category: ux

## What

In HistoryPanel.razor, add a visible line above the diff such as "Changes from <time> to the saved text", using the version's time as the list shows it. Keep the existing aria-label. Update the spec text and tests.

## Why

The diff shows no heading, so it is not clear which version is being compared with the current text.

## Notes

Proposed by job 174-note-history (review-ux round 1, nit 3).

Proposed by job 174-note-history (`factory/jobs/174-note-history/`).
