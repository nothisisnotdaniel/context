# 738 Mac updates don't wait for Apple signing

Status: done (backlog item #800, job 1066)
From: Context #800, 2026-12-27

## Context

Mac builds are ad-hoc signed until Apple signing is set up (#164). After an update macOS may ask again for permissions such as Keychain access and screen recording; this has not been tested.

## Decision

The Mac app updates itself with ad-hoc signed builds now. docs/release.md says that macOS may ask again for permissions. Apple signing takes over once #164 is done.

Ad-hoc signing does not show who made a build, and the updater checks no signature. Until #164, Mac updates share the trust model in [release.md](../release.md): an update is trusted only as an HTTPS download from this repository's GitHub releases, so whoever can write a release there can run code on every installed copy.
