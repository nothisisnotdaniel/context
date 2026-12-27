# 738 Mac updates don't wait for Apple signing

Status: accepted
From: Context #800, 2026-12-27

## Context

Mac builds are ad-hoc signed until Apple signing is set up (#164). After an update macOS may ask again for permissions such as Keychain access and screen recording; this has not been tested.

## Decision

The Mac app updates itself with ad-hoc signed builds now. docs/release.md says that macOS may ask again for permissions. Apple signing takes over once #164 is done.
