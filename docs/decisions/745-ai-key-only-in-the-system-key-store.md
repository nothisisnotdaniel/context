# 745 The AI key lives only in the system key store

Status: done (backlog item #485, job 1087)
From: Context #485, 2026-12-28

## Context

The data folder is synced, backed up and readable as plain files. Linux has no supported key store in Context.

## Decision

The API key is stored once per computer in the system key store, never in a file. Without a key store AI stays off and Context says why.
