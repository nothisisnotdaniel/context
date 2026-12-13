# 536 Find out why a Release run on develop failed on 29 November

As the user, I want the failed prerelease explained and fixed, so that develop prereleases are published every time.

Category: ci

## What

Run 46264808539: the desktop-windows job ended with `release not found` and 0.2.1-develop.225 was left as a draft. Find the cause (for example, another run cleaning up old prereleases, or a lookup that does not see drafts), fix it, and make a rerun safe. Say what to do with the leftover draft; do not delete it.

## Why

Once every develop commit must build a prerelease, this failure would block or hide one.

## Notes

One identical workflow for both factories and every project, planned on 2026-11-29 for the week of 1 December.
