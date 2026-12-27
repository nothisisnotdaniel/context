# 740 A restore never writes into an existing graph

Status: accepted
From: Context #824, 2026-12-28

## Context

Restoring over the notes in use could destroy newer notes.

## Decision

A restore goes only into a new, empty folder, which is added to the list of graphs. The open graph stays open and unchanged.
