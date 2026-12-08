# 575 Nit from PR #19: src/Context.Desktop/SettingsPanel.razor:1043 — Once `Sidebar te

Category: tidy-up

## What

src/Context.Desktop/SettingsPanel.razor:1043 — Once `Sidebar text` or `Todo text` is changed, nothing makes it follow Text again in the open editor. Setting it to the same colour as Text only restores following after Save and reopen, and nothing in the editor shows which pickers follow → add a "same as Text" reset, or treat a value equal to Text as following again.

## Why

A reviewer found this nit in PR #19; nits don't block a merge.

## Notes

PR #19, round 1, review-ux.md
