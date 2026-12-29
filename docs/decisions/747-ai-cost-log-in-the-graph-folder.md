# 747 The AI cost log is in the graph's folder and only added to

Status: done (backlog item #826, job 1094)
From: Context #826, 2026-12-28

## Context

The budget check needs a record of what was spent, and it should move with the graph.

## Decision

Each graph's folder holds its AI cost log: date, feature, model, tokens and cost, never note text or a reply. Context only adds lines and never rewrites it.

A missing log counts as no costs, so deleting it frees the budget. When the log can't be read or written, has a damaged line, or is a link or not a regular file, no request goes out.

Limit: the lock works on one computer. When two computers sync the same folder, each sees the other's costs only after the sync, so together they can go over the budget.
