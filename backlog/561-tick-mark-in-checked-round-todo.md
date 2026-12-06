# 561 Tick mark in checked round todo checkboxes

As someone who can't always tell colours apart, I want a checked todo checkbox to show a tick, not only a coloured fill, so I can see at a glance which todos are done.

Category: ui

## What

In every theme, a checked round todo checkbox (.todo input.done:checked) shows a tick mark instead of the filled dot it shows now. Draw it without an SVG url(): an input has no ::after, so use CSS only, for example two linear-gradient backgrounds, or a wrapping element if that is cleaner. It stays a real checkbox: clicks, keys, the focus ring and the confirm flow are unchanged.

## Why

Job 577 (PR #13) made a checked box show a filled dot inside the ring, so its state no longer depends on colour alone. The user still wants a real tick, because a tick reads as done at a glance.

## Notes

Restored on 2026-12-06 after the backlog grooming dropped the old #560; the user chose to keep it. Comes from the round-1 nits of job 577 (review-ui, review-ux). A DesktopSourceTests check forbids url() images in app.css. The tick must have 3:1 contrast on the accent fill in every theme.
