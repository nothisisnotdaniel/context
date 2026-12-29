# 744 Sealed and #private notes are never sent to an AI

Status: done (backlog item #485, job 1087)
From: Context #485, 2026-12-28

## Context

The layer gets text, and text alone does not say which note it came from.

## Decision

Every AI feature hands over the source notes of its text. When one of them is sealed or tagged #private, the layer refuses the request and says why.

What counts as `#private` is the app's shared rule (`PrivateText`, see [mcp.md](../mcp.md)): the tag anywhere in the note, and every subpage below a private note. A source note that is gone or can't be read is refused, and so is a text that has `#private` in it itself.

The rule is about notes. The AI features so far send only note text, no calendar data, and this record does not decide about calendar data. Names of people in a note's text are not removed; the user sees the exact text before it is sent (record 743).
