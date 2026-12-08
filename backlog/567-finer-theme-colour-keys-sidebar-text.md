# 567 Finer theme colour keys (sidebar text, todo text, warning colours)

As someone building my own theme, I want separate colours for the right sidebar text, todo text and the warning colours, so that I can tune each part without changing everything else.

Category: feature

## What

Today one text key covers the main region, the right sidebar and the todos, and the warning colours (yellow, red) have no key at all. Add keys to ThemeColours, the theme editor and the theme file format: at least sidebar-text, todo-text, yellow and red, each defaulting to the existing colour so current themes look the same. Built-in themes keep their look; the contrast checks cover the new pairs. Fold in #564 if it is still open.

## Why

The user found the theme settings too coarse: parts that should differ share one key. Dim Cream also has a card yellow at 4.2:1 contrast that no key can fix.
