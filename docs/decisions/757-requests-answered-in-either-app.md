# 757 Decision requests can be answered in Verdict or Context, with one shared identity

Status: accepted
From: Context #687, 2026-12-31

## Context

Someone who runs only Context must be able to answer decision requests. Someone who runs both apps on one computer wants to answer in either.

## Decision

Both apps on a computer use the same identity, contacts, relay settings and requests. A request can be answered in either app, and the other app shows that answer. One request never gets two different answers from the same identity: the first saved answer counts. The rules for receiving and answering come from Verdict's shared package (Verdict#166), not from a copy in Context. If the installed Verdict is too old to share safely, Context fetches and changes nothing there and says that Verdict needs an update.
