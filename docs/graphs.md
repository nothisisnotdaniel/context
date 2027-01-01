# Graphs

Job 666: several data folders ("graphs"), one open at a time.

## Registry

- In the desktop's test start (job 1173, [testing.md](testing.md)) the app folder is the test folder, only `default` opens
  and no graph can be added (`GraphRegistry.OnlyDefault`).
- The app folder is `NoteStore.DefaultFolder()` (`<ApplicationData>/Context`), or `CONTEXT_HOME` for the CLI (job
  834, see [cli.md](cli.md)). It is also the folder of the built-in graph `default`, which is never written to
  `graphs.json`.
- `src/Context.Core/GraphRegistry.cs` owns `<app>/graphs.json`:
  `{"version":1,"graphs":[{"name":"work","path":"/abs"}],"saved":"work"}`.
  - Reads go through `BoundedFile` with a 64 KiB cap (`MaxBytes`).
  - Writes go through `PrivateFile` (a temp file and a move, `0600` off Windows). A write happens only while the
    file's bytes are still the ones read; otherwise it is `Refused` with `graphs.json changed. Try again.`
  - A missing file means "no graphs, saved = default". Nothing creates the file until a graph is registered or a
    choice is saved.
  - A wrong version, bad JSON, an entry with an invalid name or a relative path, a duplicate name, more than 20
    graphs, or a `saved` that names no graph all make the whole file unreadable (`Can't read graphs.json.`).
- Names have 1 to 32 characters (`MaxNameLength`) from `A-Z a-z 0-9 - _`. They are compared ignoring case, and
  `default` is reserved. At most 20 graphs can be registered (`MaxGraphs`). A name is only ever looked up in the
  registry and never made into a path.
- `Register(name, path)` refuses each of the following with a fixed text and leaves the registry unchanged:
  - an invalid, reserved or duplicate name;
  - a 21st graph;
  - a relative path, or one with a `.` or `..` part (the checks would see the normalised path while the stores open
    the stored one through any link before the `..`);
  - a missing path, or a path that is not a folder;
  - a path that is itself a link;
  - a real path equal to, inside or around the real path of `default` or of any registered graph.
  - off Windows (last, so the other refusals keep their texts), a folder other users can open or that isn't the user's
    (`Access` seam, by default `ProbeAccess`, read only: any group or other bit is `OpenToOthers`, `Other users can
    open that folder. Run chmod 700 on it, or choose a folder only you can open.`; with those bits clear, a folder the
    user can't list is `NotOwned`, `That folder isn't yours to open. Choose one of your own folders.`). This keeps a
    graph as private as the app folder (`0700`). The open reasons are `other users can open the folder` and
    `the folder isn't yours to open`; the app folder (`default`) is not checked.
- `CheckNewName(name)` and `CheckNewFolder(path)` (job 1088) make the same checks without writing, for a restore. A
  folder other users can open passes there, because the restore sets it to `0700` before the graph is registered.
- `Unregister(name)` removes only the entry and never touches a file. It is refused for the saved graph.
- `SaveChoice(name)` saves the graph the desktop app opens next.
- `RealPath` resolves each path part through `ResolveLinkTarget(returnFinalTarget: true)`, with at most 40 hops
  (`MaxLinkHops`); beyond that it fails. `Overlap` compares real paths ordinally, or ignoring case when
  `NoteStore.FolderIgnoresCase` says so for either side. Tests replace that probe with the `IgnoresCase` seam.
  `BeforeWrite` is a test seam that runs between the read and the write.

## Precedence and checks

`Resolve(flag, variable)` picks, in this order:

1. `--graph <name>`
2. `CONTEXT_GRAPH` (an empty value counts as unset)
3. the saved choice
4. `default`

It returns the graph's name and root, or one fixed error. A failure never falls through to another graph.

- An unknown name, from any source, gives `Unknown graph. Run 'context graphs'.` The name is not echoed.
- An unreadable `graphs.json` gives `Can't read graphs.json.`, unless the chosen name is `default` from the flag or
  the variable.
- Each open runs the registering checks again on the chosen graph. A failure gives
  `Can't open graph <name>: <reason>.`, with reasons such as `the folder is missing`, `the folder is a link` or
  `the folder is the same as, inside or around another graph's folder`.
- `default` itself may be a link; it is compared by its real path.

## Command line

See [cli.md](cli.md) for `--graph`, `CONTEXT_GRAPH` and `context graphs`.

`item <n> --open` is refused with `The desktop app opens graph <saved>. Switch graphs there first.` when the chosen
graph is not the saved one. The open request and the running lock stay in the app folder.

## Desktop

- At start, `Program.cs` resolves the saved choice (no flag and no variable; `CONTEXT_GRAPH` is not read) through
  `GraphStart.TryOpen` before any store is built.
- These stay in the app folder, whatever graph is open: `graphs.json`, the crash log, the `DesktopStartup` lock,
  `OpenRequestWatcher` and `UpdateLog`. Everything else (stores, settings, index, calendar, themes, watcher) uses the
  graph's root.
- When the saved graph fails, Photino can't show a native prompt before its window runs, and it exits when its
  first window closes. So the prompt is shown inside the main window:
  - `App.razor` shows `GraphPromptView` until `PhotinoGraphPrompt.Started`.
  - The text is `Context can't open graph <name>: <reason>.`, or `Context can't read graphs.json.` when the file
    can't be read.
  - `Open default` saves `default` (`GraphStart.Ask`, the one `SaveChoice` outside `DesktopActions.cs`; a refused
    save still starts on `default`), then starts the data and hotkeys and shows `Main`.
  - `Quit` closes the window and writes nothing.
  - Only the first answer counts.
  - Tests use `FakeGraphPrompt` through `IGraphPrompt`.
- The window title is `Context` for `default` and `Context · <name>` otherwise (`GraphStart.Title`).
- `DesktopState.Graphs` and `ActiveGraph` hold the registry and the open graph. `GraphList()` returns a `GraphsView`
  (rows with `Name`, `Path`, `Open`, `Saved` and `Registered`, or `Unreadable`).
- `DesktopActions.RegisterGraph`, `UnregisterGraph`, `SwitchGraph` and `RestoreGraph` are the only callers of the
  registry's write calls. `UnregisterGraph` also refuses the open graph (`The open graph can't be removed.`).
  `RestoreGraph` (job 1088, see [backup.md](backup.md#restore)) registers the restored folder through the same private
  method as `RegisterGraph`.
- Settings' *Graphs* section is described in [desktop-pages.md](desktop-pages.md).
- Switching needs a restart: `Switch and close` saves the choice and closes the window through `CloseGuard`.
  It is on every graph that is neither open nor saved. The saved graph that is not open shows `opens next time` and
  `Close Context` instead, which only closes the window through `CloseGuard` and writes no choice.

## MCP server

The MCP server (`context [--graph <name>] mcp`, job 668) takes a graph the same way as every command: `--graph
<name>`, then `CONTEXT_GRAPH`, then the saved choice, then `default`, resolved once at start through
`GraphRegistry.Resolve`. Its tools always read that root; a `graph` argument in a tool call is ignored. See
[mcp.md](mcp.md).
