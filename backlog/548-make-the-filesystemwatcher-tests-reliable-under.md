# 548 Make the FileSystemWatcher tests reliable under full-suite load

As the user, I want the FileSystemWatcher tests in Context.Desktop.Tests to pass in every full run, so that a red run always means a real regression.

Category: test

## What

In full dotnet test runs (load average about 6), 4 to 6 watcher timing tests fail, a different set each run, while DataWatcherTests, OpenRequestWatcherTests and ScreenshotFolderWatcherTests pass alone (95 of 95). Seen failing: ScreenshotFolderWatcherTests.NoImageYet_ImportedOnARetry, ScreenshotFolderWatcherTests.Locked_RetriedFiveTimesThenGivenUp, OpenRequestWatcherTests.ItemRequest_RaisesNoShow, DataWatcherTests.Watcher_BurstOfWrites_OneRefresh. Find the timing dependence and make them wait for the event or state they check (ScaledTiming where a fixed bound is needed), without weakening any assertion. Show several full runs under load with no watcher failure.

## Why

Job 568 (#313) saw these fail in every full run of its build and approval, though it touched no watcher code. Flaky failures hide real ones and make every job argue that a red run is unrelated.

## Notes

Proposed by job 568-slim-claude-md (review-code nit 1).
