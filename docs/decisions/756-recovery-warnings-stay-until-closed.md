# 756 Recovery warnings stay until closed and stack

Status: accepted
From: Context #533, 2026-12-31

## Context

The status bar held one message, so the next one, even "Saved.", replaced a recovery warning and lost the only pointer to the recovered files.

## Decision

- A recovery warning stays until the user closes it with its own x. Several warnings are listed together, each with its file paths; a new one never replaces an older one.
- Ordinary messages and errors show in their own line below the warnings.
- A recovery copy that could not be checked is listed and labelled "not checked", never left out silently.
- Context never deletes a recovery file by itself.
