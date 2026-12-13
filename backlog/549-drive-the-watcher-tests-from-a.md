# 549 Drive the watcher tests from a fake event source

Category: test

## What

Let DataWatcher, OpenRequestWatcher and ScreenshotFolderWatcher take an injectable event source (internal), with the real FileSystemWatcher as the default. Drive DataWatcherTests, OpenRequestWatcherTests and ScreenshotFolderWatcherTests from a fake source that raises events at once, keeping a few real-watcher smoke tests out of the main collection.

## Why

Job 570 (#548) made the watcher tests wait for a live watcher, but they still fail when macOS fseventsd is saturated by other work (events 20-50 s late or lost), so AC-7 was accepted as measured. With a fake source a red run means a real regression.

## Notes

Follow-up from job 570 (PR #11). See its build.md for the load measurements.
