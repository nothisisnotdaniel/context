# 551 DataWatcher.Fire: do not keep an old refresh task when Refresh throws

Category: tidy-up

## What

In DataWatcher.Fire, when Refresh() throws, clear or set the stored refresh task explicitly instead of `refresh = started ?? refresh`.

## Why

Round 2 code nit of job 570: harmless today because Quiet only checks IsCompleted, but the intent is clearer.

## Notes

Nit from job 570 round 2 review-code.md.
