# 750 The decision screen is Verdict's shared component

Status: done (backlog item #835, job 1125)
From: Context #685, 2026-12-28

## Context

The user wants the same interface for deciding in Verdict and Context.

## Decision

Context uses the decision screen from Verdict's package on GitHub Packages instead of its own copy. Building Context needs a token for that source. Changes to the screen are made in Verdict.

The token is read-only. It comes from the environment on a developer's machine and from a secret in CI and release builds, and is never committed or logged. The package's version is pinned in the lock files, and package source mapping in `nuget.config` lets Verdict's package come only from that source and all others only from nuget.org.
