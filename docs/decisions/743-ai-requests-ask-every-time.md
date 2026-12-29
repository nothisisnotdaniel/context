# 743 Every AI request goes through one layer and asks first

Status: done (backlog item #485, job 1087)
From: Context #485, 2026-12-28

## Context

Several planned features (#59, #95, #486, #487, #488) want to send note text to an AI. No AI code exists yet.

## Decision

Context uses the Claude API through one Core layer. The layer shows the exact text and the model and sends only after the user agrees, each time. It uses Anthropic's official C# package. AI is off in every graph until the user turns it on there.
