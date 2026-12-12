# 572 Nit from PR #19: src/Context.Desktop/wwwroot/app.css:588 — "Todo text" applies o

Category: tidy-up

## What

src/Context.Desktop/wwwroot/app.css:588 — "Todo text" applies only to `.todo .text`; todo lines in the person and review panels (`.person-todo`, `.review-todo`) stay in the main text colour, so a custom Todo text colour looks uneven across pages → apply `--todo-text` to those todo rows too, or say in the docs or label that it covers only the todo lists.

## Why

A reviewer found this nit in PR #19; nits don't block a merge.

## Notes

PR #19, round 1, review-ui.md
