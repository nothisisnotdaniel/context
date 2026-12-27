# 739 What a backup holds

Status: accepted
From: Context #482, 2026-12-28

## Context

A graph's data folder holds the calendar link, which works like a password, and sealed notes whose key never leaves the computer's key store. A backup ZIP may end up in places the user doesn't control.

## Decision

A backup leaves out the calendar link; the user pastes it again after a restore. Sealed notes go into the backup as they are and stay sealed.
