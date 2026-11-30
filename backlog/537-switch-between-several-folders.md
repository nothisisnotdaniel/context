# 537 Switch between several folders (graphs)

As a user, I want to keep several separate note folders and switch between them, so that I can keep work and private notes apart, as with Logseq graphs.

Category: feature

## What

Let the user register several data folders (graphs), each with its own notes, todos, calendar and index, and switch the active one in the desktop app. One graph is active at a time. The command line can switch too: `--graph <name>` for one call, the environment variable `CONTEXT_GRAPH` for a shell, and a saved choice shared with the desktop app. Order of precedence: `--graph`, `CONTEXT_GRAPH`, saved choice, default folder. A command lists the known graphs.

## Why

A single data folder mixes everything. Separate graphs keep contexts apart and make it easy to try things in a throwaway folder.

## Notes

Today there is one root, `<ApplicationData>/Context`. The active graph should also be selectable for the MCP server (#106) and the Logseq import (#492).
