# 733 A series is the appointments with the same Uid

Status: done (backlog item #481, job 1061)
From: Context #481, 2026-12-27

## Context

The appointment page is to show the todos of all occurrences of a series (#481), so it needs one rule for which appointments belong together. Titles can change or repeat; the calendar gives the occurrences of a series the same Uid.

## Decision

Appointments belong to the same series when they have the same Uid. For this, titles are never compared. An occurrence that the calendar gives a different Uid does not count as part of the series.

This covers the todos of a series on the appointment page (`MeetingSeriesTodos`). The list of earlier meeting notes (`MeetingSeries`) is older and keeps its own rule: the same Uid and the same title.
