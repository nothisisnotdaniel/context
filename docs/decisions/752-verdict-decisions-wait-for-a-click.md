# 752 A decision from Verdict changes a note only after a click

Status: done (backlog item #688, job 1138)
From: Context #685, 2026-12-28

## Context

Verdict drops decisions into a folder at any time, with text by other people.

## Decision

Context shows that a decision has arrived and writes it into the note only after the user confirms it. The same holds for a later, different answer.

The confirmation shows the exact text that will be written and the note it goes into. Context refuses links, anything that is not a regular file, and a decision that names a question number Context doesn't have. A decision that names no question, because it started in Verdict, still goes to the decisions note after a click.

Names and reasons come from other people, so they are written in a way that creates no tags, links or other markers in the note. Nothing is overwritten when the question was changed or removed in the meantime. Verdict's parser refuses a file that is damaged, too large or of an unknown version (Verdict#159).
