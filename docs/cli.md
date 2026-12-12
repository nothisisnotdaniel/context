# Command line

Read this before you change a `context` command, its output, its exit codes or its options.

## Command line

- **Command line (scriptable):** `context <command> [args]` runs one command through `Cli`
  (`src/Context/Cli.cs`) and exits; no arguments is the usage error `No command given. Run 'context help'.`
  (exit code 2, the data folder is not created). `Cli(stdout, stderr,
  folder, today, now, HttpMessageHandler, timesFolder)` (it takes no stdin and no environment, so no command can read
  either; `Program.cs` resolves the Times folder, see Day's end) writes plain text only (results on stdout with `\n` line ends, tab-separated
  columns; errors on stderr), no markup and no prompt; `int Run(args)` never throws.
  Commands (matched ignoring case): `help`/`--help`/`-h` (never reads the folder), `version`/`--version` (prints
  `Context <version>` from `AppVersion.Current`: the assembly's informational version without `+...`; never reads the
  folder), `capture <text...>`
  (`Inbox.Capture`: controls to spaces, trimmed, 1-1000 chars, appends `- yyyy-MM-dd HH:mm <text>` to `inbox.md` via
  `ReadForEdit` + `SaveIfUnchanged`, retries 3 times on a change on disk; a missing inbox is created as `# inbox\n` +
  the line through `NoteStore.CreateWithText`, temp file + no-overwrite move), `todos` (`<date>\t<text>` or `<date> <HH:mm>\t<text>`, no number; job 201: the merged list with note todos as `<date or ->\t<text>\t<note>`; a bad `context.db` still prints the `todos.json` todos, then `Can't read context.db.`, exit 1; `--json` adds `note` to every todo),
  `todo add <date> [HH:mm] <text...>` (`TodoInput` rules; prints `Added: <date>[ <HH:mm>] <text>`; job 614: a
  `todos.json` another writer keeps locked, or any failed write, is `Can't write todos.json.` on stderr, exit 1), `todo add every <weekday|day|month> <text...>` (job 168,
  `TryParseRepeat`; prints `Added: <due> <text>`; a bad unit is the usage error `That repeat isn't valid. Type: context
  todo add every <weekday|day|month> <text>.`, no text `A repeating todo needs a repeat and text. ...`),
  `todo done <text...>` (arguments joined with one space, then
  `TodoPicker.Pick`, see Todos: `Done: <text>`, plus `Next: <yyyy-MM-dd>` for a recurring todo, or exit 1 with the no-todos, no-match or several-matches line;
  like `todo add`, a locked or unwritable `todos.json` is `Can't write todos.json.`, exit 1;
  no text is a usage error), `notes`, `note show <name...>`,
  `tags [tag...]` (`<tag>\t<count>` or note names), `current` (the
  current view's sections as text: `Today, <date>`, `Times` (job 277, only when `Booked`: `arrival\tHH:mm`,
  `leaving\tHH:mm` only when left, `left\t<H:mm>`, `checkpoint\t[#<n> ]<name>` only when open, each value one line;
  `Unreadable` writes `Can't read Times' day file for <date>.` to stderr, exit 1, the rest unchanged), `Appointments`,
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
  exit 1; a failed write is `Can't write <name>.`, exit 1; no arguments, `--json` is a usage error),
  `search [--from yyyy-MM-dd] [--to yyyy-MM-dd] [--times] <text...>` (job 379: the options, any case and order, come
  before the text; a bad or missing date or a repeated `--from`/`--to` is the usage error `Type: context search [--from
  yyyy-MM-dd] [--to yyyy-MM-dd] [--times] <text>.`, a start after the end the usage error `The start date is after the
  end date.`, both before the folder is read; `#<n>` is a work item query; Times' folder is read only with `--times` or
  `--json`; `--times` adds `times\t<yyyy-MM-dd>\t<#n or empty>\t<names joined ", ">\t<H:mm>` rows after the note
  lines; `--json` always adds `times:[{date,workItem,names,minutes,open}]`, `workItem` null without one; after the
  output `Can't read Times' folder.` and `Skipped <k> unreadable Times day file(s).` on stderr, exit 1. Job 170:
  `search <text...>` (see Full-text search: arguments joined with one space; `<name>\t<line number>\t<line>`
  per hit, both through `OneLine`, exit 0, no hits no output; blank is the usage error `Type: context search <text>.`
  before the folder is read; too short `Type at least 3 characters to search.`, too long `Search text can be at most
  200 characters.`, bad db `Can't read context.db.`, all exit 1),
  `decisions [--full] [tag...]` (jobs 180, 343, 349, see Decision log: arguments other than `--full` (any case) joined
  with one space as the tag; per decision `<yyyy-MM-dd>\t<#!d1234, #!dab12-1234 or empty>\t<note name>\t<people joined
  ", ">\t<headline>`, each through `OneLine`, `--full` the whole text instead of the headline, exit 0, none no output),
  `decisions <reference>` (job 349: `1234`, `#!d1234`, `ab12-1234` or `#!dab12-1234`, any case; prints `#!d<ref>`,
  `Note: <name>`, `Date: <date>`, `People: …`, `Also in: <notes joined ", ">` when there are copies, a blank line, then
  each text line through `OneLine`, exit 0; an unknown one `No decision #!d<ref>.`, exit 1). A reference mixed with
  other arguments, or an invalid tag, is the usage error `Type: context decisions [--full] [tag] or context decisions
  <reference>.` before the folder is read; bad db `Can't read context.db.`, exit 1; `--json` is a usage error;
  `decisions` creates a missing `decision-folder.json`), `capture`, `dayend`, `new` and `import` number the written
  note's `!d` markers (job 349, see Decision log),
  `dayend [today|yyyy-MM-dd]` (job 171, see Day's end: `DayEnd.CloseDay` for today or that day, printing
  `Updated <D>.` and `Moved <n> todo(s) to <D+1>.`, exit 0; a sensitive D or D+1 note `Cli.SensitiveText`, a bad
  `todos.json` `Can't read todos.json.`, a failed write `Can't write <name>.`, all stderr only, exit 1; any other or a
  second argument, or `--json`, is a usage error before the folder is read; never reads or writes `settings.json`),
  `standup` (job 265, see Standup: prints `Standup.Compose` for today and exits 0 after the usual migrate; a bad
  `todos.json` still prints the text with its `- Can't read todos.json.` lines, writes `Can't read todos.json.` to
  stderr and exits 1; any argument, `--json` too, is the usage error `Type: context standup.` before the folder is
  read; writes nothing apart from the migrate),
  `meeting [<n>|<H:mm>|<title...>] [--book]` (jobs 167, 381, see Meeting note: prints the note like `note show`,
  creating it first; `MeetingNote.Select` picks: no argument (or a blank one) the running timed appointment, else the
  next timed one today (`There is no current or next appointment today.`); a single all-digits argument is number `n`
  of today's `current` list (`There is no appointment <n> today.`; `0` or an overflow is the usage error
  `Cli.MeetingNumberForm`); `H:mm`/`HH:mm` the first timed one running then (`There is no appointment at H:mm
  today.`); other words, joined by one space, a title (exact ignoring case, else contains; `There is no appointment
  called <text> today.`); no appointments is `There are no appointments today.`, a sensitive one `Cli.SensitiveText`, a
  failed write `Can't write <name>.`, all exit 1. `--book` (any position and case, once; not with `--json`, which is a
  usage error) then runs Times through the injected `ITimesRunner` (`Program` passes `TimesProcessRunner`, 10 s; tests
  `FakeTimesRunner`) with `MeetingNote.BookingArguments`: `checkpoint`, `H:mm`, `#<position>` when the note's first
  work item is on `TimesProjects.Read(timesFolder)`, then `BookingName` (one-line title without work item tokens,
  collapsed, leading `#`/`-` dropped so Times never reads a project or an option, max 200, else `Meeting`); success adds `Booked <H:mm> <name> in Times.`, a failure (`BookingOutcome`:
  not installed, timed out, `Times refused the booking: <first output line>`, all-day) is one stderr line and exit 1
  after the printed note; it fetches the feed once and never opens `context.db`),
  `new <title...> [--template <name...>]` (job 165: title words joined with one space; `--template` matched ignoring
  case; prints `Created <name>`; with a template see Templates, without one the plain `# <title>\n` note through
  `Create`; an invalid title or an existing note gives the `ValidateTitle` text or `Note <name> already exists.`, every
  refusal one stderr line, exit 1; a failed write `Can't write <name>.`; no title, `--template` without a name or
  `--json` is a usage error before the folder is read),
  `item <n> [--json] [--open]` (job 280, see Work items),
  `import <path>` (job 602: every todo line outside fences saved as a global `GLATER`/`GNOW`/`GDONE` todo, see
  Logseq notation in [storage.md](storage.md); a file that grows past 5 MB by that rewrite is refused, exit 1,
  `Can't import a file over 5 MB with its todos as global todos: <path>`), `export <note> <path>` (paths relative to the current directory, no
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
  `{key,value,notes:[]}` (`find`), `{query,results:[{note,line,text}],times:[{date,workItem,names,minutes,open}]}` (`search`; `line` an int; job 379 `times`), `{today,appointments:[{start,end,allDay,
  title,location,related:[{name,tags,words}]}],calendar:{status,cachedAt,unreadableFiles},due:[{due,text,overdue}],linkedNotes:[{name,tags}],
  times:{arrival,leaving,leftMinutes,checkpoint:{workItem,name}}}` (job 277: `times` `null` for None and Unreadable, which
  has plain's stderr line and exit code; `leaving` `null` until left, `leftMinutes` an int, can be negative; absent = `null`, tags raw without `#`, times `yyyy-MM-ddTHH:mm:sszzz` in the zone; `due`/`linkedNotes` `null` when
  unreadable, `related` `null` when `context.db` can't be read),
  `{from,to,changedNotes:[{name,modified}],doneTodos:[{due,done,text}],overdue:[{due,text}],appointments:[{start,end,
  allDay,title,location}],calendar:{status,cachedAt,unreadableFiles}}` (`review`; `doneTodos` from the done log, `due` `null`
  without a due date, `null` when `done.md` is unreadable; `overdue` `null` when `todos.json` is unreadable). Names and order are a public contract (`CliJsonTests`, README). Errors stay text; with `help` or a
  write command it is a usage error before anything is read. `README.md` has PowerShell examples.
  - **Removed secret option (job 273):** an argument that starts with the removed secret option is a usage error in any position (ignoring case), checked before anything else, `--json`, `help` and `version` included: `That option was removed. Run 'context help'.`, exit 2, never echoed, the folder untouched.
