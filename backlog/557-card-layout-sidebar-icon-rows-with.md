# 557 Card layout: sidebar icon rows with foldable sections

As someone who likes Woday's calm layout, I want the left sidebar to show icon-plus-label rows under small grey headings that fold, so it is easy to scan.

Category: ui

## What

In every theme, the left notes sidebar shows each entry as an icon plus a label. The selected row is a rounded block. Section headings (for example favourites, folders, tags) become small grey labels that fold their section open and closed, and the fold state is remembered like other collapse state. Keep every existing feature, shortcut and resizer.

## Why

Part (b) of #554's layout, split off because it changes markup.

## Notes

From job 577's spec, Out of scope (b). notes-region in src/Context.Desktop/Main.razor. Keep 4.5:1 contrast and visible focus rings; keyboard users must be able to fold sections.
