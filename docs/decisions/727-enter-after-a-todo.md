# 727 Enter after a TODO starts a plain line

Status: accepted, not built yet (backlog item #727)
Date: 2026-12-19

## Context

Enter on a TODO line gave a new unchecked TODO of the same kind (jobs 329 and 602), so every line after a TODO
was a TODO again. User feedback (GitHub issue #97) asked for a plain line instead.

## Decision

- Enter on a TODO of any kind (local, global, done, carried) gives a plain line: at the end of the line a new plain
  item, in the middle a split whose second half is plain. This holds in normal notes, outline notes and on a
  collapsed TODO.
- Alt+Enter on a TODO gives a new unchecked TODO of the same kind (done gives open, carried gives local); in the
  middle of the text it splits the line into two TODOs. On any other line Alt+Enter is Enter.
- Shift+Enter stays a line break inside the same item, and Enter on an empty TODO keeps its handling.
