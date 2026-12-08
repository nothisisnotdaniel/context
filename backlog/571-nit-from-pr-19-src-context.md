# 571 Nit from PR #19: src/Context.Desktop/SettingsPanel.razor:927 — for the Cream bas

Category: tidy-up

## What

src/Context.Desktop/SettingsPanel.razor:927 — for the Cream base, the expanded right sidebar takes its colours from the card block (app.css:184-188), and the collapsed rail keeps `--text`. The frame "Sidebar text" picker therefore seems to change nothing visible; only "Cards: Sidebar text" does. Check in the app, then hide or explain the frame picker.

## Why

A reviewer found this nit in PR #19; nits don't block a merge.

## Notes

PR #19, round 1, review-code.md
