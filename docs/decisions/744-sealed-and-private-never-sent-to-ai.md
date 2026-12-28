# 744 Sealed and #private notes are never sent to an AI

Status: accepted
From: Context #485, 2026-12-28

## Context

The layer gets text, and text alone does not say which note it came from.

## Decision

Every AI feature hands over the source notes of its text. When one of them is sealed or tagged #private, the layer refuses the request and says why.
