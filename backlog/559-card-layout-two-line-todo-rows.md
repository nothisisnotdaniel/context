# 559 Card layout: two-line todo rows with round checkboxes

As someone who likes Woday's calm layout, I want todo rows with round checkboxes and a small second line for date and time, so lists are calm and easy to scan.

Category: ui

## What

In every theme, todo rows get round checkboxes, a second small grey line with date and time (the time in the accent colour when overdue), and tags as small tinted pills. Group headings are small grey labels. Keep every existing feature and shortcut of the todo list.

## Why

Part (d) of #554's layout, split off because it changes markup.

## Notes

From job 577's spec, Out of scope (d). todos-region in src/Context.Desktop/Main.razor. Overdue must not rely on colour alone; keep 4.5:1 contrast.
