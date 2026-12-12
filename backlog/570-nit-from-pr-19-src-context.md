# 570 Nit from PR #19: src/Context.Desktop/wwwroot/app.css:588 — `--todo-text` colours

Category: tidy-up

## What

src/Context.Desktop/wwwroot/app.css:588 — `--todo-text` colours only `.todo .text`. Todo text drawn in rows without the `todo` class (for example the person, review and done panels) stays in `--text`, although the key is labelled "Todo text". Either colour those rows too, or say in the docs which lists the key covers.

## Why

A reviewer found this nit in PR #19; nits don't block a merge.

## Notes

PR #19, round 1, review-code.md
