# 576 Pick a day calendar shows an empty panel

Category: bug

## What

The top bar calendar (Pick a day) opens as a wide, empty-looking panel: only the next-month arrow shows. The global `table { width: 100%; table-layout: fixed }` rule makes the day grid inside the `width: max-content` popover resolve to about 1,000,000px wide, so the month name and the days sit far off-screen. Give `.day-pick .day-pick-grid` its own `width: auto; table-layout: auto` so the popover is again only as wide as its month header and grid, in the top bar and in the sidebar calendar, in every theme. Add a test that pins the rule.

## Why

The calendar in the top bar is how the user jumps to any day; right now it cannot be used at all.

## Notes

Reproduced with app.css in a browser: `.day-pick` measured 1,000,018px wide and `.day-pick-grid` 1,000,000px. Adding `.day-pick .day-pick-grid { table-layout: auto; width: auto; }` brought the popover to 216px with the whole month visible.
