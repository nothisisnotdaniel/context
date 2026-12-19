# 729 Split view: two note panes side by side

Status: accepted, not built yet (backlog item #729; any page in a pane is a follow-up item)
Date: 2026-12-19

## Context

User feedback (GitHub issue #97) asked for an icon to see several pages side by side. The app keeps one open note
today; a split needs a pane model.

## Decision

- Two panes, side by side, 50/50 at first, with a draggable divider. A top bar button opens the split; the quick
  switcher then picks the note for the new pane.
- At first a pane shows notes only. A view (Journal, Decisions, Settings, ...) opened while split covers both panes
  until it is closed, then the split comes back. Any page in a pane is the follow-up item.
- One note is never in both panes: opening it focuses the pane that shows it.
- A page opened from the sidebar, the quick switcher, a link or Back goes into the active pane. The outline, More
  actions, Back/Forward (one trail per pane) and Mod+S follow the active pane.
- Both panes and the divider position are kept across restarts. Each pane has a close button; the other pane stays.
  Focus mode keeps both panes.
