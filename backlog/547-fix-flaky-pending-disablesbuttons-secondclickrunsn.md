# 547 Fix flaky Pending_DisablesButtons_SecondClickRunsNothing test

Category: test

## What

TimesTodayButtonsTests.Pending_DisablesButtons_SecondClickRunsNothing (Context.Desktop tests) failed 1 in 10 runs on its own and 1 in 5 in parallel batches during job 535. Its WaitForAssertion (around line 430) waits on a fake-runner list that changes off the renderer with no render after it, so bUnit never retries the check. Make the test wait on observable state instead, without weakening what it checks, and confirm with many runs in a row and runs alongside a second full Desktop suite run, giving counts and load averages.

## Why

A random failure on CI blocks merges and starts needless fix jobs.

## Notes

Proposed by job 535-flaky-test-238.3ba3256f84264f7a8a7bb25cdcac76a7 (build.md AC-8(c), review-code round 1 nit 1).
