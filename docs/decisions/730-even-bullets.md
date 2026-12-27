# 730 Even bullet points in the note editor

Status: done (backlog item #730, job 984)
Date: 2026-12-19

## Context

Plain items used the browser's disc while TODOs drew their own 6 px circle, global todos had a second accent dot,
and the bullet of an item starting with a heading was cut off (GitHub issue #97).

## Decision

- The note editor draws one bullet for plain items and TODOs alike, in normal and outline notes.
- A global todo's bullet is that bullet in the accent colour; there is no extra dot.
- TODOs have no tinted background; the checkbox marks a TODO and the accent bullet a global one.
- The bullet of an item that starts with a heading has the same size as every other bullet and is centred on the
  heading's first line. (Decided by the user on 2026-12-27, job 1069, in place of "grows with the heading".)
- Todo sub-bullets outside the editor (sidebar, All todos, person pages, board cards) stay smaller on purpose.
