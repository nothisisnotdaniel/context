# 740 A restore never writes into an existing graph

Status: done (backlog item #824, job 1088)
From: Context #824, 2026-12-28

## Context

Restoring over the notes in use could destroy newer notes.

## Decision

A restore goes only into a new, empty folder, which is added to the list of graphs. The open graph stays open and unchanged.

The ZIP is untrusted input, and a restore writes nothing outside the new folder: absolute paths, `..`, links, special files, duplicate names, damaged entries and files that a backup leaves out are not restored. It stops at 10 GB of unpacked data or when the disk has too little room. The number of entries has no limit of its own. This was accepted on 2026-12-28.
