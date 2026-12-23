# 731 CONTEXT_HOME sets the CLI app folder

Status: accepted
From: Context #725, 2026-12-23

## Context

The context tool must run in a Linux container against a mounted, synced Context folder, and had no way to choose its app folder (always ApplicationData/Context).

## Decision

The environment variable CONTEXT_HOME sets the context command-line tool's app folder. Program.cs reads it; Cli reads no environment. The desktop app ignores it. A missing folder is created; a relative path is resolved from the current directory.
