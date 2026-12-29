# 735 The release pull request gives entries their version

Status: done (backlog item #527, job 1060)
From: Context #527, 2026-12-27

## Context

The version of a release is only known from the title of its pull request, and the release workflow commits nothing back.

## Decision

When a release is prepared, one command collects the waiting entry files into CHANGELOG.md under the version, and the result is committed in the release pull request. A check fails a release pull request that has no section for its version. The release workflow itself still commits nothing.
