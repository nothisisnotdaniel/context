# 728 Decisions open as their own view in the middle column

Status: accepted, not built yet (backlog item #728)
Date: 2026-12-19

## Context

The Decisions icon showed the decision list above the open note in the same scrolling column, so the note was
pushed out of view and the list felt like it replaced the page (GitHub issue #97).

## Decision

- The decision list is its own view that fills the middle column, like a People page. No note shows while it is
  open; the left and right sidebars stay.
- Clicking a decision opens its note at the decision paragraph and closes the view.
- Close shows the note that was open before, at the same scroll place.
- Back counts the view: Back from a note opened from it returns to the list, and Back from the list returns to the
  note you came from.
