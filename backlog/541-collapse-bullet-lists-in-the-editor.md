# 541 Collapse bullet lists in the editor

As a user, I want to collapse and expand bullet list items that have sub-items, and see lines connecting nested bullets as in Logseq, so that I can hide detail and follow the structure of long notes.

Category: feature

## What

A list item with sub-items can be collapsed and expanded with a control next to its bullet and with a keyboard shortcut. The collapsed state is remembered when the note is closed and reopened. The note's text is not changed by collapsing.

Nested bullets are joined by thin vertical thread lines, as in Logseq: each list item with sub-items shows a line running down from under its bullet alongside its sub-items, in a muted colour that works in every theme (light, dark, Cream, Dim Cream). A collapsed item shows no line, because its sub-items are hidden. The lines are display only and never change the Markdown.

## Why

Long outlines are hard to scan, and without the lines it is hard to see which sub-items belong to which bullet. Logseq users expect both.

## Notes

Where the state is kept is left open, as long as the Markdown stays plain.
