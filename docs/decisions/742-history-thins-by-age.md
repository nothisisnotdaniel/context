# 742 Note history is thinned by age

Status: done (backlog item #825, job 1092)
From: Context #825, 2026-12-28

## Context

Dropping the oldest versions first lets one busy week push out last year.

## Decision

History keeps every version of the last 7 days, one per day for 3 months, then one per week, with 50 versions and 25 MB per note as the upper limit. Above the limit the last 7 days go down to one per day first, then the oldest daily versions become weekly, and only then the oldest versions go.

Protected versions (record 741) are never thinned and don't count towards the limits.
