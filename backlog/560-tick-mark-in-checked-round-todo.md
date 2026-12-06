# 560 Tick mark in checked round todo checkboxes

As someone who can't always tell colours apart, I want a checked todo checkbox to show a tick, not only a coloured fill, so I can see at a glance which todos are done.

Category: ui

## What

In every theme, a checked round todo checkbox (.todo input.done:checked) shows a tick mark inside the accent fill, drawn without an SVG url() (for example a rotated border on a ::after pseudo-element is not possible on an input, so use a CSS-only approach such as a background gradient pair or a wrapping element if needed). It stays a real checkbox: clicks, keys, focus ring and the confirm flow are unchanged.

## Why

Job 577's UI and UX reviewers noted that the round checkbox shows its checked state only as an accent fill, which is hard to read for colour-blind users.

## Notes

Job 577 round 1 nits (review-ui, review-ux). A DesktopSourceTests check forbids url() images in app.css. The tick must have 3:1 contrast on the accent fill in every theme.
