# 746 Each graph has its own AI budget, checked before sending

Status: done (backlog item #826, job 1094)
From: Context #826, 2026-12-28

## Context

AI requests cost money. The key is shared by all graphs of a computer, but the graphs serve different purposes.

## Decision

Each graph has its own monthly AI budget. Before sending, Context works out the highest possible cost of the request and refuses it when that no longer fits what is left this month. There is no overall limit across graphs.
