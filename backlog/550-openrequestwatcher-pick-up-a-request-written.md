# 550 OpenRequestWatcher: pick up a request written before the watcher is live

Category: bug

## What

When OpenRequestWatcher starts, scan the request folder once for a request file already there and handle it as if an event had come, so a request written right as the app starts is not missed.

## Why

Under heavy load fseventsd drops writes made before its stream is live (seen in job 570), so a request written at app start can be lost.

## Notes

Found in job 570 (#548).
