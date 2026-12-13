# 559 Card layout: two-line todo rows with round checkboxes

As someone who likes Woday's calm layout, I want todo rows with round checkboxes and a small second line for date and time, so lists are calm and easy to scan.

Category: ui

## What

In every theme, todo rows get round checkboxes, a second small grey line with date and time (the time in the accent colour when overdue), and tags as small tinted pills. Group headings are small grey labels. Keep every existing feature and shortcut of the todo list.

## Why

Part (d) of #554's layout, split off because it changes markup.

## Notes

From job 577's spec, Out of scope (d). todos-region in src/Context.Desktop/Main.razor. Overdue must not rely on colour alone; keep 4.5:1 contrast.

Backlog grooming 2026-12-06: #560 was merged into this item. Its story follows; do both.

### 560 Tick mark in checked round todo checkboxes

As someone who can't always tell colours apart, I want a checked todo checkbox to show a tick, not only a coloured fill, so I can see at a glance which todos are done.

Category: ui

## What

In every theme, a checked round todo checkbox (.todo input.done:checked) shows a tick mark inside the accent fill, drawn without an SVG url() (an input has no ::after, so use CSS only, for example two linear-gradient backgrounds, or a wrapping element if that is cleaner). It stays a real checkbox: clicks, keys, focus ring and the confirm flow are unchanged.

## Why

Job 577's UI and UX reviewers noted that the round checkbox shows its checked state only as an accent fill, which is hard to read for colour-blind users.

## Notes

Job 577 round 1 nits (review-ui, review-ux). A DesktopSourceTests check forbids url() images in app.css. The tick must have 3:1 contrast on the accent fill in every theme.

Backlog grooming 2026-12-06: job 577 already made the round checkboxes (AC-6) and tinted tag pills (AC-4). What is left: the second date/time line, the grey group headings and the tick mark (#560).
