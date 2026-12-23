# 732 No owner-only modes under CONTEXT_HOME

Status: accepted
From: Context #725, 2026-12-23

## Context

A CONTEXT_HOME folder is often a Syncthing or container mount whose permissions the tool does not own; the owner-only check (refusing group/other bits, chmod 700) would block it.

## Decision

While CONTEXT_HOME is set, the tool skips all owner-only mode handling: no folder permission check and no chmod of new files, folders or graph folders. Files follow the mount's own modes. Without CONTEXT_HOME the owner-only checks and 0600/0700 modes stay as they are.

## Consequences

The risk is accepted on purpose: on a mount open to other users, its own permissions are the only protection of the
notes, so files there may be readable by them. docs/cli.md (**App folder**) says that the mount's modes apply.
