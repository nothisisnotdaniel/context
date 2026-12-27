# 741 Protected versions are never removed automatically

Status: accepted
From: Context #483, 2026-12-28

## Context

A note's history drops its oldest versions at 50 versions or 25 MB, so a version that matters could disappear unnoticed.

## Decision

A version the user protects is never removed automatically. At most 50 versions per note can be protected; they come on top of the normal limits of 50 versions and 25 MB.
