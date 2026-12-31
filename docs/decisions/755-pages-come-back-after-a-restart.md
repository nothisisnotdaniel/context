# 755 Pages come back after a restart, without search text or filters

Status: done (backlog item #886, job 1156)
From: Context #886, 2026-12-31

## Context

After a restart only a split of two notes came back; a page was forgotten.

## Decision

- A split comes back with its notes and pages. If only a page was open, Context starts with that page. If only a note was open, it starts as before, with the start note.
- A page comes back fresh: no search text, filter or typed text is saved to disk.
- A saved split from an older version still opens, and a page that can't be shown never stops the start.
