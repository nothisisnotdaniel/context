# 749 A decision is not turned back into a question in Context

Status: done (backlog item #685, job 1110)
From: Context #685, 2026-12-28

## Context

The user could change !d back to ?d by hand. Verdict can reopen a request; Context has no such state.

## Decision

Context has no reopening. When a decided number stands behind ?d in a note, Context turns it back into !d on saving and says so. A changed mind is a new question. A question that is no longer needed is closed as decided with that outcome.
