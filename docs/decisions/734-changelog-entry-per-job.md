# 734 Every job adds its own changelog entry file

Status: done (backlog item #527, job 1060)
From: Context #527, 2026-12-27

## Context

Users should see what changed in a version (#527, #801). Several pull requests of this repository are open at once, and all of them adding a line at the same place in one file would conflict.

## Decision

Every job adds one small entry file, one or two plain sentences on what changed for the user, to the changelog folder. No job edits CHANGELOG.md itself. Entries hold no private data.
