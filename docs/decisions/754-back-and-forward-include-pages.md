# 754 Back and Forward include pages

Status: done (backlog item #885, job 1150)
From: Context #885, 2026-12-31

## Context

The trail of a pane holds notes only, so a page (Decisions, Journal, Search and the others) is lost once a note opens from it.

## Decision

- Back and Forward step through notes and pages in the order they were shown, one trail per pane, and also without a split.
- Back to a page shows the same filter or search text and scroll position, with up-to-date entries. This is kept only until Context closes, never on disk. Text typed into Settings is never kept.
- Back to something that is open in the other pane focuses it there.
