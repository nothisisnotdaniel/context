# Command line

Read this before you change a `context` command, its output, its exit codes or its options.

## Command line

- **Command line (scriptable):** `context <command> [args]` runs one command through `Cli`
  (`src/Context/Cli.cs`) and exits; no arguments is the usage error `No command given. Run 'context help'.`
  (exit code 2, the data folder is not created). `Cli(stdout, stderr,
  folder, today, now, HttpMessageHandler, launcher)` (it takes no stdin and reads no environment, so no command can
  read either; job 668: `mcp` hands the resolved root to the init property `Mcp` (`IMcpHost`), whose `StdioMcpHost`
  from `Program.cs` serves MCP over the standard input and output, see [mcp.md](mcp.md); job 666: `Program.cs` reads `CONTEXT_GRAPH` and passes it as the init property `GraphVariable`, and
  `folder` stays the app folder, see **Graphs** below) writes plain text only (results on stdout with `\n` line ends, tab-separated
  columns; errors on stderr), no markup and no prompt; `int Run(args)` never throws.
  Commands (matched ignoring case): `help`/`--help`/`-h` (never reads the folder), `version`/`--version` (prints
  `Context <version>` from `AppVersion.Current`: the assembly's informational version without `+...`; never reads the
  folder), `capture <text...>`
  (`Inbox.Capture`: controls to spaces, trimmed, 1-1000 chars, appends `- yyyy-MM-dd HH:mm <text>` to `inbox.md` via
  `ReadForEdit` + `SaveIfUnchanged`, retries 3 times on a change on disk; a missing inbox is created as `# inbox\n` +
  the line through `NoteStore.CreateWithText`, temp file + no-overwrite move), `todos` (`<date>\t<text>` or `<date> <HH:mm>\t<text>`, no number; job 201: the merged list with note todos as `<date or ->\t<text>\t<note>`; a bad `context.db` still prints the `todos.json` todos, then `Can't read context.db.`, exit 1; `--json` adds `note` to every todo; job 657: the first column of a stored todo ends in ` active` and ` high`/` low` when set, e.g. `2026-10-29 09:00 active high`, and `--json` adds `status` (`active`/`open`) and `priority` (`high`/`normal`/`low`) after `note`, both `null` for a note todo),
  `todo add <date> [HH:mm] <text...>` (`TodoInput` rules; prints `Added: <date>[ <HH:mm>] <text>`; job 614: a
  `todos.json` another writer keeps locked, or any failed write, is `Can't write todos.json.` on stderr, exit 1), `todo add every <weekday|day|month> <text...>` (job 168,
  `TryParseRepeat`; prints `Added: <due> <text>`; a bad unit is the usage error `That repeat isn't valid. Type: context
  todo add every <weekday|day|month> <text>.`, no text `A repeating todo needs a repeat and text. ...`),
  `todo done <text...>` (arguments joined with one space, then
  `TodoPicker.Pick`, see Todos: `Done: <text>`, plus `Next: <yyyy-MM-dd>` for a recurring todo, or exit 1 with the no-todos, no-match or several-matches line;
  like `todo add`, a locked or unwritable `todos.json` is `Can't write todos.json.`, exit 1;
  no text is a usage error), `notes`, `note show <name...>`,
  `tags [tag...]` (`<tag>\t<count>` or note names), `current` (the
  current view's sections as text: `Today, <date>`, `Appointments`,
  `Due`, `Linked notes`; no row caps, `Due` lines as
  `<date>\t<text>`; its error lines go to stderr and make the exit code 1), `review` (job 169, see Review view:
  `Review, <from> to <to>` (`yyyy-MM-dd`), then `Changed notes` (`<yyyy-MM-dd HH:mm>\t<name>`), `Done todos`
  (job 293: the done log's entries, `<done date>\t<text>`, or `No todos done.`; the heading is left out when
  `done.md` can't be read), `Overdue` (`<due>\t<text>`) and `Next week` (`<date>\t<time>\t<title> (<location>)`,
  `(no title)`), every other heading always printed; the offline line on stdout like `current`; unreadable calendar
  files, the failed feed, `Can't read todos.json.` and then `Can't read the done log.` on stderr, exit 1, the rest
  still printed; any argument is a usage
  error before the folder is read), `today` (the daily note, see Daily
  note: prints it like `note show`, creating it first when it is missing; a sensitive one is `Cli.SensitiveText`,
  exit 1; a failed write is `Can't write <name>.`, exit 1; no arguments, `--json` is a usage error; job 1181: a missing
  note comes from the daily template, and a template problem is one stderr line, exit 0),
  `search [--from yyyy-MM-dd] [--to yyyy-MM-dd] <text...>` (job 379: the options, any case and order, come
  before the text; a bad or missing date or a repeated `--from`/`--to` is the usage error `Type: context search [--from
  yyyy-MM-dd] [--to yyyy-MM-dd] <text>.`, a start after the end the usage error `The start date is after the
  end date.`, both before the folder is read; `#<n>` or `AB#<n>` (any case,
  job 1019) is a work item query; job 632: no other option, so a word such as `--times` is part of the text). Job 170:
  `search <text...>` (see Full-text search: arguments joined with one space; `<name>\t<line number>\t<line>`
  per hit, both through `OneLine`, exit 0, no hits no output; blank is the usage error `Type: context search <text>.`
  before the folder is read; too short `Type at least 3 characters to search.`, too long `Search text can be at most
  200 characters.`, bad db `Can't read context.db.`, all exit 1),
  `decisions [--full] [tag...]` (jobs 180, 343, 349, see Decision log; job 1110: decided ones only, no `?d` question:
  arguments other than `--full` (any case) joined with one space as the tag; per decision
  `<yyyy-MM-dd>\t<#!d1234, #!dab12-1234 or empty>\t<note name>\t<people joined ", ">\t<headline>`, each through
  `OneLine`, `--full` the whole text instead of the headline, exit 0, none no output), `decisions <reference>` (job 349:
  `1234`, `#!d1234`, `ab12-1234` or `#!dab12-1234`, any case; prints `#!d<ref>`, `Note: <name>`, `Date: <date>`,
  `People: …`, `Also in: <notes joined ", ">` when there are copies, a blank line, then each text line through
  `OneLine`, exit 0; an unknown one or an open question `No decision #!d<ref>.`, exit 1). A reference mixed with other
  arguments, or an invalid tag, is the usage error `Type: context decisions [--full] [tag] or context decisions
  <reference>.` before the folder is read; bad db `Can't read context.db.`, exit 1; `--json` is a usage error;
  `decisions` creates a missing `decision-folder.json`), `capture`, `dayend`, `new` and `import` number the written
  note's `!d` and `?d` markers (jobs 349, 1110, see Decision log), `dayend [today|yyyy-MM-dd]` (job 171, see Day's end:
  `DayEnd.CloseDay` for today or that day, printing `Updated <D>.` and `Moved <n> todo(s) to <D+1>.`, exit 0, with a
  template problem as one stderr line (job 1181); a
  sensitive D or D+1 note `Cli.SensitiveText`, a bad `todos.json` `Can't read todos.json.`, a failed write `Can't write
  <name>.`, all stderr only, exit 1; any other or a second argument, or `--json`, is a usage error before the folder is
  read; never reads or writes `settings.json`), `standup` (job 265, see Standup: prints `Standup.Compose` for today and
  exits 0 after the usual migrate; a bad `todos.json` still prints the text with its `- Can't read todos.json.` lines,
  writes `Can't read todos.json.` to stderr and exits 1; a calendar that throws while it is read (job 958) prints the
  text with `- Can't read the calendar.` in place of the appointment lines, writes `Can't read the calendar.` to stderr
  (after the todos line when both apply) and exits 1, never with the exception's text; any argument, `--json` too, is
  the usage error `Type: context standup.` before the folder is read; writes nothing apart from the migrate),
  `meeting [<n>|<H:mm>|<title...>]` (job 167, see Meeting note: prints the note like `note show`,
  creating it first; `MeetingNote.Select` picks: no argument (or a blank one) the running timed appointment, else the
  next timed one today (`There is no current or next appointment today.`); a single all-digits argument is number `n`
  of today's `current` list (`There is no appointment <n> today.`; `0` or an overflow is the usage error
  `Cli.MeetingNumberForm`); `H:mm`/`HH:mm` the first timed one running then (`There is no appointment at H:mm
  today.`); other words, joined by one space, a title (exact ignoring case, else contains; `There is no appointment
  called <text> today.`); no appointments is `There are no appointments today.`, a sensitive one `Cli.SensitiveText`, a
  failed write `Can't write <name>.`, all exit 1 (job 632: there is no `--book`; such a word is part of the title); it fetches the feed once and never opens `context.db`),
  `new <title...> [--template <name...>]` (job 165: title words joined with one space; `--template` matched ignoring
  case; prints `Created <name>`; with a template see Templates, without one the plain `# <title>\n` note through
  `Create`; an invalid title or an existing note gives the `ValidateTitle` text or `Note <name> already exists.`, every
  refusal one stderr line, exit 1; a failed write `Can't write <name>.`; no title, `--template` without a name or
  `--json` is a usage error before the folder is read),
  `item <n> [--json] [--open]` (job 280, see Work items),
  `import <path>` (job 602: every todo line outside fences saved as a global `GLATER`/`GNOW`/`GDONE` todo, see
  Logseq notation in [storage.md](storage.md); a file that grows past 5 MB by that rewrite is refused, exit 1,
  `Can't import a file over 5 MB with its todos as global todos: <path>`; job 927: the source is opened no-follow, so a
  path whose last part is a symbolic link is a special file, `Can't import an empty or special file: <path>`, exit 1;
  job 1181: a daily template goes to `templates/<title>`, a second one or a sensitive `templates` is refused, exit 1),
  `export <note> <path>` (paths relative to the current directory, no
  `~`). When `Migrate(out n)`
  replaced bad todo ids, `todos`, `todo add`, `todo done`, `current` and `review` first write one extra stderr line,
  `Fixed a bad todo id in todos.json.` or `Fixed <n> bad todo ids in todos.json.` (fixed text, the bad value is never
  echoed), and otherwise behave, print and exit as on a valid file; the next run writes no such line. Before that, the
  same commands (and `standup` and `item`) check for old todo boxes (PR #33 round 8): the CLI never runs the one-off
  todo marker conversion (job 329) or the move to Logseq notation (job 602); only the desktop app does. Old `- [ ]`,
  `- [x]`, `- { }` and `- {x}` lines stay byte for byte, and the todo commands don't show them (only keyword lines
  are todos). While a note has such a line and the desktop's record is missing (`TodoNotationMigration.Pending`: one
  pass, each note read once, stops at the first hit, no scan once both records exist), the command first writes one
  stderr line, `Some notes still have old todo boxes, which todo commands don't see. Open the Context app once to
  change them to Logseq notation.`, then runs as usual (stdout and exit code unchanged). Exit codes: 0 success,
  1 error (one stderr line, nothing on stdout; `current` may write both), 2 usage error (one stderr line ending in
  `Run 'context help'.`; unknown commands never touch the folder). All text from disk goes through `SafeText.Clean`
  (one-line fields also `\n` to space). Tests (`CliTests`) use the
  internal constructor with a fixed zone.
  **`--json`** (job 148; exact token ignoring case, any position, repeats allowed, removed before parsing) makes
  `version`, `todos`, `notes`, `note show`, `tags`, `find`, `search`, `current`, `review` and `item` write one compact object + `\n`
  (`CliJson.cs`, `Utf8JsonWriter` with the default encoder, so `+ & ' <` and non-ASCII are `\uXXXX`): `{version}`,
  `{todos:[{due,time,text}]}` (`time` `HH:mm` or `null`), `{notes:[{name,locked}]}`, `{name,text}`, `{tags:[{tag,count}]}` or `{tag,notes:[]}`,
  `{key,value,notes:[]}` (`find`), `{query,results:[{note,line,text}]}` (`search`; `line` an int), `{today,appointments:[{start,end,allDay,
  title,location,related:[{name,tags,words}]}],calendar:{status,cachedAt,unreadableFiles},due:[{due,text,overdue}],linkedNotes:[{name,tags}]}` (absent = `null`, tags raw without `#`, times `yyyy-MM-ddTHH:mm:sszzz` in the zone; `due`/`linkedNotes` `null` when
  unreadable, `related` `null` when `context.db` can't be read),
  `{from,to,changedNotes:[{name,modified}],doneTodos:[{due,done,text}],overdue:[{due,text}],appointments:[{start,end,
  allDay,title,location}],calendar:{status,cachedAt,unreadableFiles}}` (`review`; `doneTodos` from the done log, `due` `null`
  without a due date, `null` when `done.md` is unreadable; `overdue` `null` when `todos.json` is unreadable). Names and order are a public contract (`CliJsonTests`, README). Errors stay text; with `help` or a
  write command it is a usage error before anything is read. `README.md` has PowerShell examples.
  - **Removed secret option (job 273):** an argument that starts with the removed secret option is a usage error in any position (ignoring case), checked before anything else, `--json`, `help` and `version` included: `That option was removed. Run 'context help'.`, exit 2, never echoed, the folder untouched.
  - **Graphs (job 666, see [graphs.md](graphs.md)):** a leading `--graph <name>` (exact token ignoring case, only
    before the command, once; `--json` is removed first) picks the graph. A second `--graph`, a missing name or a name
    starting with `-` is the usage error `Type: context --graph <name> <command> with --graph once, before the command.`
    (exit 2, nothing read). After the command it is no option. Without the flag `CONTEXT_GRAPH` (empty = unset), then
    the saved choice in `graphs.json`, then `default` (the app folder) picks it. The graph is resolved after the
    arguments were checked and before the command runs; every command that reads the data folder uses its root
    (`Session.Root`). A failure is one stderr line, exit 1, and no other graph is used: `Unknown graph. Run 'context
    graphs'.` (name not echoed), `Can't read graphs.json.` or `Can't open graph <name>: <reason>.`. `help` and
    `version` never resolve a graph. `context graphs` lists `default\t<path>`, then each registered graph
    `<name>\t<path>` in registry order (paths through `OneLine`), with a third column `saved` on the saved one; `--json`
    prints one array `[{"name","path","saved"}]` (`saved` a bool; `CliJson.Array`). Any argument or a leading
    `--graph` is the usage error `Type: context graphs [--json] with nothing else.`; an unreadable `graphs.json` is
    `Can't read graphs.json.`, exit 1. It never creates the data folder. `item <n> --open` on a graph other than the
    saved one is `The desktop app opens graph <saved>. Switch graphs there first.` (exit 1, no request written); the
    request and the running lock stay in the app folder.
    **App folder (job 834):** `CONTEXT_HOME` (empty = unset; the command line only, the desktop app ignores it) sets
    the app folder, the folder of `graphs.json`, the settings and `default`, in place of `NoteStore.DefaultFolder()`.
    `Program.cs` reads it and the current directory and passes them as the init properties `HomeVariable` and
    `WorkingFolder`. A relative path is resolved from the current directory, and a missing folder is created (its
    missing parents too). It is worked out after the arguments were checked and before a graph is resolved, so `help`,
    `version` and usage errors never create it, and under it `context graphs` creates it and lists
    `default\t<full CONTEXT_HOME path>`. A path that can't be used (a file is in the way, a NUL in it) is `Can't use
    the CONTEXT_HOME folder.`, exit 1, nothing written. Under `CONTEXT_HOME` mode handling is off, with no owner-only
    modes: the run takes `PrivateFile.SkipModes()`, so new files and folders get the umask's modes, existing ones keep
    theirs (`context.db` is not tightened), and a registered graph's folder is not checked for group or other bits
    (no `chmod 700` refusal), which suits a shared or synced mount. Without `CONTEXT_HOME` every check and the
    `0600`/`0700` modes stay as above. `item <n> --open` under it is `The desktop app doesn't use CONTEXT_HOME. Unset
    it to open the page.` (exit 1, no page, no request, the desktop app not started).
    Under it every file the run writes gets the umask's mode, so on a machine with other local accounts they can read
    the notes and settings (a calendar feed URL too) unless the folder itself is closed, for example by a `0700` parent.

## Running in a container

- **Linux tool (job 838):** every release has `context-<version>-linux-x64.tar.gz`, `-linux-arm64`, `-linux-musl-x64`
  and `-linux-musl-arm64` (see [release.md](release.md)), each holding one self-contained, single-file `context`
  binary: no .NET in the image. The desktop app stays macOS and Windows only, so `item <n> --open` there is `Can't
  start the desktop app.` (exit 1), and sealed `.ctxs` notes stay locked (`notes` lists them, no command reads them).
  A short Dockerfile on the Debian-based .NET base image, which has the native libraries .NET needs:

  ```dockerfile
  FROM mcr.microsoft.com/dotnet/runtime-deps:10.0
  RUN apt-get update && apt-get install -y --no-install-recommends git && rm -rf /var/lib/apt/lists/*
  ADD context-<version>-linux-x64.tar.gz /usr/local/bin/
  RUN useradd --create-home context
  USER context
  ENTRYPOINT ["context"]
  ```

  Check the download before you build (job 935): every release also has `context-<version>-SHA256SUMS`, one
  `sha256sum` line for each Linux archive and the tool package. Download the archive and that file into the folder
  of the Dockerfile, check it there, and build only when the check prints `OK` for the archive and exits 0
  (`--ignore-missing` skips the files you did not download):

  ```sh
  gh release download v<version> --repo <owner>/<repo> \
    --pattern "context-<version>-linux-x64.tar.gz" --pattern "context-<version>-SHA256SUMS"
  sha256sum -c --ignore-missing context-<version>-SHA256SUMS
  docker build -t context-cli .
  ```

  The checksum file comes from the same release as the archives, so it proves the download is intact (not cut off
  or corrupted, and the same bytes as published), not who made it: anyone who can write a release can replace both.

  Run it with the data folder mounted and `CONTEXT_HOME` pointing at it (see **App folder** above):

  ```sh
  docker run --rm -v "$HOME/context-data:/data" -e CONTEXT_HOME=/data context-cli notes
  ```

  History needs git in the image: `item <n>`'s `Commits` section (and the MCP item tool's) reads the repository
  folders with `git log`, so without `git` it is `Can't run git.` (exit 1), and the repositories must be mounted
  too. The single file unpacks its native SQLite
  library on its first run under `$DOTNET_BUNDLE_EXTRACT_BASE_DIR` (default `$HOME/.net`), so that folder must be
  writable for the container's user, and only that user may write to it: .NET loads the extracted library from there
  and reuses a file already in it. Run as a non-root `USER` (as above), so the files written to the mounted folder
  are not root-owned. On Alpine or another musl image use the `-linux-musl-x64` or `-linux-musl-arm64`
  archive (and `apk add git`); use `-linux-arm64` on an ARM host such as an Apple silicon Mac.
