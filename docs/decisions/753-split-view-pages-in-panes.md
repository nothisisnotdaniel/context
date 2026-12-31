# 753 Split view: a page opens in one pane, Cmd+click means the other pane

Status: done (backlog item #731, job 1144)
From: Context #731, 2026-12-31
Replaces: [729](729-split-view.md)

## Context

Record 729 let panes show notes only, and a page (Journal, Decisions, Settings and the others) covered both panes until it was closed. The user wants to keep a note next to any page.

## Decision

- A page opens in one pane. While split it goes into the active pane; the other pane keeps what it shows and scrolls on its own. Closing the page brings that pane's note back.
- The same note or page is never in both panes: opening it focuses the pane that shows it.
- A plain click opens in the active pane. Cmd+click (Ctrl+click on Windows) opens in the other pane, in page lists, the sidebar, page buttons and links between notes. With one pane open it opens a split: the current note or page stays on the left. Cmd+click on a web link still opens the browser.
- Kept from 729: two panes side by side, 50/50 at first, with a draggable divider; a top bar button opens the split; the quick switcher then picks the note for the new pane; a page opened from the sidebar, the quick switcher, a link or Back goes into the active pane; the outline, More actions, Back/Forward (one trail per pane) and Mod+S follow the active pane; both panes and the divider position are kept across restarts; each pane has a close button and the other pane stays; Focus mode keeps both panes.
