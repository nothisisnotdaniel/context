# 537 Switch between several folders (graphs)

As a user, I want to keep several separate note folders and switch between them, so that I can keep work and private notes apart, as with Logseq graphs.

Category: feature

## What

Let the user register several data folders (graphs), each with its own notes, todos, calendar and index, and switch the active one in the desktop app. One graph is active at a time. The command line can switch too: `--graph <name>` for one call, the environment variable `CONTEXT_GRAPH` for a shell, and a saved choice shared with the desktop app. Order of precedence: `--graph`, `CONTEXT_GRAPH`, saved choice, default folder. A name is only matched against the registered graphs and never turned into a path. An unknown name, or one whose folder is missing, is an error and never falls through to the next source. The registry and the saved choice are kept in the app's own data folder, `<ApplicationData>/Context`, whichever graph is active. Registering refuses a folder that is a link, or one that lies inside or around another registered graph (the default folder included). Resolved paths are compared, under the file system's own case rules, and the same checks run again each time a graph is opened. The default folder itself may be a link and is compared by its resolved path. A check that fails on opening is an error that changes nothing and never falls through to another graph. A command lists the known graphs.

## Why

A single data folder mixes everything. Separate graphs keep contexts apart and make it easy to try things in a throwaway folder.

## Notes

Today there is one root, `<ApplicationData>/Context`. The graph should also be selectable for the MCP server (#106) and the Logseq import (#492). For the MCP server the user sets it when the server starts, and no tool call changes it.
