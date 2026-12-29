# 736 A meeting note's shown title is title and date

Status: done (backlog item #301, job 1065)
From: Context #301, 2026-12-27

## Context

Meeting notes are Meetings/<title>/yyyy-MM-dd, so their last name part is only a date. Outside the breadcrumb the user could not tell which meeting a note belongs to.

## Decision

Wherever the app shows the title of a meeting note on its own, it shows the meeting title and the date, by one shared rule that also covers existing notes. New meeting notes get the same text as heading. The meeting's own page lists just dates. The note's name and place do not change.
