# 569 Outline notes: every line is a bullet

As someone used to Logseq, I want a note where every line is a bullet, so that I can think in an outline without typing list syntax.

Category: feature

## What

A note is either an outline note or a prose note. New notes and daily notes start as outline notes; existing notes stay prose notes (no conversion: only a new or empty note can be made an outline note, and an outline note can be switched back to prose). In an outline note every top-level block is a bullet: the empty note shows one empty bullet with the caret in it; Enter makes the next bullet at the same level (Shift-Enter adds a line inside the bullet); Tab and Shift-Tab indent and outdent the bullet with its children; Enter on an empty indented bullet outdents it, Enter on an empty top-level bullet just stays (there is no way out of the list); Backspace at the start of a bullet joins it to the one above; Alt-Up and Alt-Down move a bullet with its children; pasted lines become one bullet each. Headings, code blocks, tables, todos and Mermaid diagrams live inside a bullet, as in Logseq. The file is plain Markdown: nested `- ` lists with two-space indentation, block content indented under its bullet; whether a note is an outline is not written into the file as a property.

## Why

Logseq users write in outlines. Today a list ends when you press Enter on an empty bullet, so a note drifts back to prose, and every bullet needs `- ` typed first.

## Notes

Decided with the user on 2026-12-08: per note, new notes default to outline, blocks inside bullets, no conversion of existing prose notes. Where the outline flag is kept (context.db or a sidecar) is left open, as long as the Markdown stays plain. A file that is not a single bullet list when opened (edited elsewhere) opens as a prose note and is not rewritten. #541 (collapse) adds folding on top of these bullets; #492 (LogSeq import) should import pages as outline notes. Mind the existing Tab binding in code blocks (job 447): inside a code block in a bullet, Tab still indents code.
