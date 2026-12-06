# 552 FolderWatch: dispose the watcher when Start() throws

As the person running Context, I want a watcher that fails to start to be cleaned up, so no FileSystemWatcher is left behind.

Category: bug

## What

In src/Context.Desktop/FolderWatch.cs (around line 62), when Start() throws after the FileSystemWatcher was built, dispose it (or have the callers dispose the watch in their catch blocks).

## Why

The security review of job 570 found that a failed start leaves the wrapper undisposed. The old code had the same gap, so it is not new, but it leaks a watcher handle on each failed start.

## Notes

Found as a low-severity nit in job 570 round 3 (factory/jobs/570-watcher-tests-reliable.bc719f5bd1924753beaa97a1af3a6635/round-3/review-security.md).
