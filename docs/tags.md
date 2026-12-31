# Tags, links, mentions and the index

Read this before you change the tag, link or mention parsers, `TagIndex` and `context.db`, or a feature built on them: work items, attributes and page types, full-text search, the decision log, the glossary, similar notes or tag boards.

## Tags

- **Tags:** the user places tags in the Markdown files, and the tags link related files together.
  The links between files are stored in a database that lives in the same `Context` app data
  folder. The Markdown files stay the source of the content.
  - `TagParser.Parse` finds `#tag` (at line start or after whitespace, a letter first, then letters,
    digits, `-`, `_`; at most 50 chars; lower-cased, distinct) and `#[tag with spaces]` (`#[` at line start or
    after whitespace, up to the first `]` on the line, not followed by `(`; trimmed, whitespace runs become one
    space, then the same rules plus spaces) outside fenced code blocks and inline backtick spans (a run of backticks up to the next run of the same length on
    the line; a run with no match is plain text; job 1122: outside a span the first backtick after an odd number of
    backslashes opens none, the rest of its run still can, and inside a span a backslash is literal, so `` `C:\` ``
    closes). A fenced code block (job 943) opens on a line whose start, after
    leading whitespace, is 3 or more `` ` `` or 3 or more `~` (an info string may follow), and closes only on a line
    whose trimmed text is a run of that same character at least as long as the opener: a fence of four backticks is
    not closed by three, `~~~~` not by `~~~`, a line of three backticks (or with an info string such as `js`) inside
    `~~~` is fenced text, and a fence never closed runs to the end. Every parser on `TagParser.LinesOutsideFences`, `NumberedLinesOutsideFences` and
    `IndexedLinesOutsideFences` (tags, links and their rename rewrite, mentions, attributes, glossary, boards, done
    log, todos and their notation conversion) uses this one rule; `DecisionParser`'s own fence check,
    `MeetingCarryOver` and `NoteHtml` (`RenderFence` and `PrivateLines`, which follows `RenderFence`'s plain
    three-backtick toggle so a `#private` line outside its `<pre>` is still left out) keep their own. A backtick run
    that opens a matched code span between `#[` and the first `]` means no bracket tag, as for links (job 943).
    Code spans come from `CodeSpans.For(line)` (in `TagParser.cs`; `null`
    for a line with no backtick, else every run's match found in one pass, so a line full of stray backticks stays
    linear), shared by the tag, link and mention parsers. `TagParser.Collapse` is the one whitespace-collapsing loop
    (`CollapseWhitespace`, `NormalizeBracket` with its early exit, and `PersonParser.Normalize` use it). `#work` and
    `#[Work]` are one tag. `TagParser.Format` shows a tag as `#tag`, or `#[tag]` when it has a space; all tag
    output uses it. `TagIndex.NormalizeTag` (for a typed tag, as in `context tags <tag>`) accepts `work`, `#work`, `[a b]`, `#[a b]`. `TagIndex` keeps the index in SQLite at `<root>/context.db` (`Microsoft.Data.Sqlite`,
    `Pooling=False`, parameterized SQL only): `notes(name, modified)` (last-write UTC ticks, NULL for a
    note that couldn't be read so it is retried), `note_tags(note, tag)`, `note_links(note, target, heading)` (job 205: `heading` is the text after the first `#` or NULL; primary key stays `(note, target)`; a database without the column gets it through `ALTER TABLE` on every open, before any query; job 295: also `whole_key` and `part_key`, the upper-invariant of the target and of `NoteLinkParser.Split(target).Note`, NULL when empty, each with an index (`note_links_whole_key`, `note_links_part_key`), added the same way), `note_people(note, person, spelling)`, `note_decisions(note, line, text, number, prefix, open, options)` (job 1110: `open` 1 for a `?d`, `options` its options as JSON; job 180, primary key `(note, line)`; job 343: one row per `DecisionParser` decision paragraph, `line` its marker line, `number` the marker's number or NULL for a bare `!d`, added by `ALTER TABLE` on open like job 205, index `note_decisions_number`; job 349: `prefix` the key's prefix (the token's, the own prefix for a plain number, a clash alias for a foreign folder's note), added the same way; written and pruned with the note's other rows), `decision_owners(prefix, number, note)` (job 349, primary key `(prefix, number)`), `decision_counter(high, prefix)` (job 343, one counter; job 1110: and the prefix it counts for), `decision_folders(guid, prefix, alias, warned)` (job 349, see Decision log; job 1110: keyed by both `guid` and `prefix`), `decision_numbers(prefix, number, decided)` and `decision_state(key, value)` (job 1110, see Open questions), `note_todos(note, line, due, text, raw)` (job 201, primary key `(note, line)`; one row per open `NoteTodoParser` line, `due` `yyyy-MM-dd` or NULL, written and pruned like `note_decisions`), `note_todo_children(note, line, seq, depth, text)` (job 675, primary key `(note, line, seq)`; one row per `ParsedNoteTodo.Children` entry, `line` the todo's line, `seq` from 0 in order, written, deleted and pruned wherever `note_todos` is), `note_topics(note, line, person, text, raw)` (job 253, primary key `(note, line)`; one row per `TopicParser` line, written and pruned like `note_decisions`; read by `Topics()`, plain notes only), `note_reviews(note, line, due, raw)` (job 256, primary key `(note)`; the first `ReviewDateParser` line of a plain note, `due` `yyyy-MM-dd`, written and pruned like `note_decisions`; read by `Reviews()`) and `note_attributes(note, key, value_key, value)` (job 157, primary key `(note, key, value_key)`, index on `(key, value_key)`) and `note_text` (job 170: FTS5 `fts5(note UNINDEXED, body, tokenize='trigram')` with FTS5 `secure-delete` on, set once in `Sync` after checking `note_text_config`; one row per plain note with its whole text, none for a note that can't be read or is over `NoteStore.MaxNoteBytes` (job 275: such a note is treated as unreadable, so it has no tag, link, people, attribute, decision, todo, topic, review or text rows and a NULL stored time); sensitive notes are never listed, so never indexed; every connection sets `PRAGMA secure_delete = ON`, so a deleted note's text doesn't linger in free pages of `context.db`; the rollback journal `context.db-journal` briefly holds the old pages and is unlinked, not zeroed, after each commit, which is outside this guarantee), `note_text_rows(note, row)` (job 295: note name -> its `note_text` rowid; re-indexing, deleting or pruning a note deletes its `note_text` row by that rowid, never `WHERE note`, and only while that row still names the note; the orphan prune goes through it; every non-upgrade `Sync` first drops each `note_text` row that is not its note's mapped row and each mapping whose row is gone or names another note, as an older version writing the same `context.db` leaves them, and clears those notes' stored time so they are re-parsed in that sync) and `note_skipped(note)` (job 295: one row per note over the cap, gone once the note is back under it, unreadable for another reason or gone). The cap counts the bytes actually read (`BoundedFile.Read` stops in its read loop): a note of exactly `MaxNoteBytes` bytes, a BOM or invalid UTF-8 bytes included, is indexed (invalid bytes decode as U+FFFD), one byte more is not. `Sync(NoteStore)` updates it
    in one transaction and only re-parses files whose time changed. `PRAGMA user_version` holds the parser
    version (`TagIndex.ParserVersion`, now 29: an escaped backtick opens no code span (job 1122); 28 was `?d` open questions (job 1110); 27: `\[`, `\]` and `\\` are escapes inside a `[[link]]`, so `[[a\]]` is no link (job 957); 26 was `~~~` fences and the at-least-as-long closing rule, and a `@[..]` or `#[..]` that runs into a code span is none (job 943); 25 was a mention with an invisible character is no mention, so no `note_people` row (job 897); 24 was the sub-bullets of open note todos in `note_todo_children` (job 675); 23 was note todos in Logseq notation, `GLATER`/`GNOW` open and `GDONE` done (job 602); 22 was `@[Surname, Firstname]` stored as `Firstname Surname` (job 609); 21 was done `- {x}`/`- {X}` note todos in `note_done_todos` (job 578); 20 was work item references also as `AB#<n>` in `note_items` (job 381); 19 was `Term:: meaning` glossary lines in `note_glossary` (job 380); 18 was decisions as `!d` paragraphs with a `prefix` and `number` (job 349); 17 was `#!d` paragraphs with a number (job 343); 16 was an `affiliation::` value as a comma-separated list (job 332); 15 was note todos as `- { }` lines, `- [ ]` a note checkbox (job 329); 14 was `note_text_rows`, `note_skipped` and the `note_links` key columns; 13 was `#<n>` work item references in `note_items`; 12 was `review:yyyy-MM-dd` lines in `note_reviews`; 11 was `next: @[Name] topic` lines in `note_topics`, no longer note todos; 10 was the heading of a `[[Note#Heading]]` link in `note_links.heading`; 9 was open `- [ ]` lines in `note_todos`; 8 was `Decision:` lines in `note_decisions`; 7 was note text in `note_text`; 6 was a link target that runs into a code span is no link); when it is lower, `Sync` clears every stored time and empties `note_text` and `note_text_rows` in the same
    transaction (so all notes are re-parsed and their text written once) and then sets it. Bump it whenever parsing changes. Queries: `Tags()`, `Reviews()`, `NotesWithTag`,
    `NoteTags()`, `FindNote`, `Links` (job 295: reads `note_links` only through `TagIndex.LinksSql`, `WHERE note = $note OR whole_key IN ($k, $kmd) OR part_key IN ($k, $kmd)` with `$k` the upper-invariant name and `$kmd` = `$k` + `.MD`, so no `SCAN note_links`; then `NameLookup.ResolveLink` as before), `Skipped()` (job 295: the `note_skipped` names, ignoring case, then ordinal), `People()`, `NotesMentioning`, `NotesWithAttribute(key, value)` (by `AttributeParser.ValueKey`), `NotesWithoutAttribute(key)`, `AttributeValues(key)` (job 291: the `(Note, Value)` rows of `note_attributes` for the key, value as stored, by note (ordinal), then `rowid`), `Search(text, select)` (job 295: calls `select(note, body)` per row of `note_text MATCH $q` and keeps the non-null results, so no body is held after its row; `$q` the text as one FTS5 phrase: `"` + text with `"` doubled + `"`, always a parameter, so FTS syntax is literal), `Decisions(tag?)` (job 343: `IndexedDecision(Note, Line, Number, Text, Modified)` rows of `note_decisions` joined to `notes` with a stored time, `Modified` UTC, leaving out a numbered row whose note is not the number's owner; a tag keeps the notes with that `note_tags` row), `DecisionByKey(prefix, n)`, `DecisionHeadlines(keys)` (owned only), `DecisionOwners(prefix)`, `ReserveDecisionNumbers(prefix, count, taken?)` (one shared counter), `OwnedDecisionTexts(prefix)`, `DecisionFolderAliases()`, `MarkDecisionFolderWarned(guid)` and `MoveDecisionOwners(old, new)` (jobs 343, 349, see Decision log), `NoteTodos()` (`NoteTodo` rows of `note_todos` joined to `notes` with a stored time; job 675: each with its `note_todo_children` rows in `seq` order as `Children`, a row with a depth outside 1..6 skipped). A database that can't be opened or isn't valid throws `TagIndexException` (an
    `IOException`) and is never deleted or overwritten. The file database waits up to `TagIndex.BusyTimeout` (5 s; an
    internal constructor argument shortens it for tests) for another process's lock, and `Sync` starts with
    `BEGIN IMMEDIATE`, so the desktop app and a command-line run can share it. `TagsView.Build`, `LinksView.Build`
    and `CurrentView.Build` call `Sync` first and report that error as a view kind or flag (`IndexUnreadable`); the
    command line (`tags`, `current`) then writes `Can't read context.db.` to stderr and exits 1, the desktop shows it.
  - **Note links:** `NoteLinkParser.Parse` finds `[[Note name]]` anywhere in a line (`[[`, text with no unescaped `[` up to the
    first unescaped `]` on the line, then `]]`; job 957: `\[`, `\]` and `\\` are escapes, every other `\` is literal,
    and `Parse`, `LineLinks` and `Split` give the decoded target (`NoteLinkText.Unescape`; `NoteLinkText.Escape` and
    `Format` write one, unchanged for a name without `[` or `]`); trimmed; empty or over 403 decoded chars (`MaxTargetLength` = `NoteStore.MaxNameLength + 3`) is no link; distinct ignoring
    case, first spelling kept), skipping fences and code spans through `TagParser.LinesOutsideFences` and
    `CodeSpans` (shared, not copied). A backtick run that opens a matched code span between `[[` and that first `]`
    means no link, and the scan goes on at that span (job 163: ``[[a `b]] c` `` is no link; ``[[a`b]]`` links to ``a`b``). It scans
    each line once (cached next `]`, `[` and code-span start). `[[...]]` is never
    a tag and `#[...]` never a link; `|alias` is part of the target. `NoteLinkParser.FindSpans(markdown)` (job 206) is the
    same scan (`ParseLine`, `TagParser.IndexedLinesOutsideFences`) with every link, repeats included, as
    `NoteLinkSpan(Line, Offset, Target)` (`Offset` is the trimmed target's index in the text, `Target` as written); its
    distinct decoded targets are exactly `Parse`'s. **Link rewriting on rename** (job 206, `NoteLinkRewriter.cs`, pure strings):
    `Rewrite(text, NameLookup before, oldName, newName)` replaces only the note-part characters of each link whose text
    before the first `|` resolves through `before.ResolveLink` to `oldName` or `<oldName>/...` with the new full name
    (a written trailing `.md`, `#heading`, `|alias`, spaces, CRLF and BOM stay; code, `[[#Intro]]`, other and missing
    notes stay); the same instance when nothing changes or the names differ only in case. `TryRewrite(..., after, ...)`
    also checks the round trip (every link parses through `FindSpans` in the same place and each rewritten one resolves
    through the post-rename names to the expected name and heading; a new title with `#`, `|` or a backtick
    fails when a link changes; since job 957 a `[` or `]` in the new name is written escaped, and an escaped link to the
    old name is found). **Heading links** (job 205): `NoteLinkParser.Split(target)`
    gives `NoteLinkTarget(Note, Heading?)`, split at the first `#`, both trimmed, `Heading` null when nothing follows the `#`
    (`[[#Intro]]` has an empty note part: a heading of the note it is in). Targets are stored as written and
    resolved only at query time by `NameLookup.ResolveLink` (the whole target through `NameLookup.Resolve` first, with no heading, so
    `[[C# notes]]` finds a note named `C# notes`; then the note part with its heading; `Resolve` is like `context note show`: as written, then without one `.md`; exact, then
    ignoring case), never turned into a path, so a link to a missing note starts working once the note exists. `Links`
    merges tag links and note links into one `NoteLink` per other note (`Direction` `None`/`To`/`From`/`Both`,
    `Missing` = a `To` target that names no note, one row per note part (`Gamma#A` and `gamma` are one), shown as the
    first stored spelling of that part (rows read `ORDER BY note, target`); `[[#Intro]]` gives no row); never the note itself. The desktop shows
    the direction as `links to`, `linked from`, `both ways` or `links to (missing)` (nothing for a link by shared
    tags only) in `LinksPanel`; the command line has no links command (removed in job 173).
  - **People:** (job 156) `PersonParser.Parse` finds `@[Name]` (`@[` at line start or after whitespace, up to the first
    `]` on the line, not followed by `(`; trimmed, whitespace runs become one space; must pass `NoteStore.ValidateTitle`,
    so `/ \ : ..` and the like are no mention; distinct ignoring case, first spelling kept), skipping fences and code
    spans through the shared `TagParser` helpers. Job 943 (`ParserVersion` 26): a backtick run that opens a matched
    code span between `@[` and that first `]` means no mention, and the scan goes on at that span (``@[a `b] c` `` is
    no mention; ``@[a `b]`` alone is the mention ``a `b``), as for links since job 163; the editor folds casing as
    `PersonParser.Key` (`ToLowerInvariant`) does, U+0130 kept (docs/desktop-editor.md). `@[...]`, `#[...]` and `[[...]]` never match each other's parser.
    Job 609 (`ParserVersion` 22): `Normalize` turns `Surname, Firstname` (exactly one `,`, both trimmed parts
    non-empty) into `Firstname Surname` through `PersonParser.SwapSurname` (a pure reorder, then `ValidateTitle` on the
    swapped name, length included; the collapse reads at most `MaxTitleLength + 2` characters), so `@[Schmidt, Anna]`
    is `Anna Schmidt` for mentions, `NormalizeTyped`, `.ics` `CN`s and Outlook attendees; other comma names stay as
    they are, and the note keeps its raw text. Job 897 (`ParserVersion` 25): a name with an invisible character
    (`SafeText.IsInvisible`) fails `ValidateTitle`, so it is no mention; the editor's `normalizePerson` in
    `markdown.js` refuses the same names through its `hasInvisible` mirror. `PersonAliases.Resolve`/`PersonKey` apply the same swap to a queried
    name; `aliases::` parts are split at `,` first, so they never swap. The editor's `normalizePerson` does the same.
    Job 694: `People.SurnameFirst(title)` gives the name an older `people/Surname, Firstname` page's mentions now go
    to, and the desktop offers to rename or merge such a page (see [desktop-pages.md](desktop-pages.md)).
    `note_people` keys a mention by `PersonParser.Key` (lower case) and keeps the spelling. A person's page is the note
    `people/<Name>` (`People.PersonNote`, `People.PersonOf`: a direct subpage of the top-level `people`, ignoring case);
    its own mentions never count. `People()` gives each person once with the number of mentioning notes, shown by the
    page's title, else the ordinal-first spelling. `IcsParser` reads each `ATTENDEE`'s `CN` (normalized like a mention)
    into `Appointment.Attendees`; the address is never read out. Job 483: also the first valid `ORGANIZER` `CN` into
    `Appointment.Organizer`, and `ROLE=OPT-PARTICIPANT`/`NON-PARTICIPANT` (trimmed, any case) attendees also into
    `OptionalAttendees` (a subset of `Attendees` in its order; every other role is required); both are ctor parameters
    after `attendees` (pass `uid:` by name) and part of `Equals`; occurrences carry the series', an override has its own.
    `MeetingPeople.For(appointments)` (Core) gives `MeetingPerson(Name, MeetingRole)`: the first non-null organizer, then
    required, then optional attendees, first-seen order, once per `PersonParser.Key` with the first spelling, the
    organizer never repeated, required in any appointment = required. `PersonView.Build` lists the mentioning notes and the
    appointments (calendar files and the cached Exchange copy, no download) whose title or location mentions the
    person or whose attendee matches, latest first. **Todos** (job 159): `PersonView.Build(..., todos)` (optional
    `TodoStore?`) adds `OpenTodos` (`List()` order) and `DoneTodos` (job 361: `ListAllDone` order, archived ones included) whose text mentions the person
    (`PersonParser.Parse` + `aliases.PersonKey` at query time, as for appointments; nothing stored in `context.db`, no
    `ParserVersion` change), `TodosUnreadable` for a bad `todos.json`, `ArchiveUnreadable` for a bad `todos-archive.json` (job 361) and `DoneDate(todo)` (the day in `Zone`); todo
    mentions count for `Kind`. `PersonParser.Segments(line)` splits one-line text into `PersonSegment(Text, Name)`
    (plain: `Name` null; every mention occurrence, same rules as `Parse`; joined texts give the input). The desktop
    `TodoPanel` draws each mention as `<button class="mention">` (raw text, full text in `title`) inside the todo's
    row, click stopped there; `OnPerson` (normalized name) goes to `Main.OpenMention`. `PersonPanel` adds
    `Open todos` (due, text) and `Done todos` (done date, text), each only when non-empty, no checkboxes; the red
    `Can't read the todos.` line for a bad `todos.json`; (job 487) `PersonView.NoteTodos` holds the open note todos
    (`index.NoteTodos()`, the person's own page included) whose text mentions the person (`Holds`), by due (undated
    last), note ignoring case, ordinal, line, empty when the index can't be read, counted for `Kind`; the red `p.todo-archive-unreadable` `Can't read the todo archive.` for a bad archive; empty line `No notes, appointments or todos mention <name>.`
    The editor shows a mention as a `mention` chip; following it calls
    `DesktopActions.OpenPerson`, which creates `people` (`# people\n`) and the page (`CreateChild`) only on that click,
    and refuses when the top-level `people` is sensitive. The new page gets the `person` type's template
    (`PageTypes.Template`: a blank line and one `<attr>::` line per attribute) through `CreateChild(parent, title, body)`.
    **Aliases** (job 158, `PersonAliases.cs`): `PersonAliases.Parse(attributes, title)` splits every `aliases::` value
    at `,`, normalizes each part with `PersonParser.Normalize` (empty/invalid skipped), distinct by `Key` (first
    spelling kept), the page's own title dropped. Only direct person pages (`People.PersonOf`, any `type::`) supply
    them; other notes, subpages, `types/` pages and sealed files don't. The one rule, `Resolve(name)`: a key equal to a
    person page's title (ignoring case) is that person, else the alias of exactly one person page is that person
    (`Person(title)`), else `Ambiguous(titles)` (sorted ignoring case, then ordinal) or `None`; an unresolved key is
    its own person entry. `PersonKey(name)` is the key mentions group by; `Clashes(title)` gives the page's aliases
    that are shared (`Alias <a> is also used by <titles>, so @[<a>] links to no one.`) or another person's title
    (`Alias <a> is another person's name, so @[<a>] links to them.`); `AmbiguousText` is
    `@[<name>] is an alias of more than one person: <titles>.` (all raw; front ends clean). `TagIndex.Aliases()` builds
    the rule at query time from the person pages in `notes` and their `note_attributes` rows (`key = 'aliases'`);
    `People()` (each note counted once per resolved person), `NotesMentioning` and `PersonName` resolve both the typed
    name and every stored mention through it, so an alias edit counts on the next `Sync` with no rescan and no
    `ParserVersion` change. `PersonAliases.Load(store)` reads the person pages directly (never throws), used by
    `OpenPerson` and by `PersonView` when the index can't be read. `PersonView` resolves the typed name and
    appointment title/location mentions and attendee names the same way, and has `AliasClashes` (when the name is a
    person page) and `AmbiguousWith`. `OpenPerson` opens the resolved person's page and refuses an
    ambiguous name (`ActionReason.Ambiguous`, the hint as text, nothing written).
  - **Work items** (job 280, `WorkItemParser.cs`, `WorkItemView.cs`, `GitCommitLog.cs`, `DesktopRequest.cs`):
    `WorkItemParser.Parse` finds `#<n>` (work item numbers) at line start or after whitespace: 1 to 9 ASCII
    digits, the first 1-9, not followed by a letter, digit, `-`, `_` or `#`; outside fences and code spans (shared
    helpers); distinct, first-seen order; never a tag. Since job 381 also `AB#<n>` (Azure Boards; `AB` in any case,
    at line start or after whitespace, same digit and end rules; the reported start stays the `#`).
    `RemoveReferences(line)` drops every such token. `TryParseNumber` reads a typed number
    (optional `#`).
    `note_items(note, item)` holds them per plain note (written and pruned like `note_decisions`);
    `TagIndex.NotesWithItem(n)` leaves out the item's own page. A work item's page is `items/<n>` (`WorkItems.PageNote`,
    `ItemOf`: a direct subpage of the top-level `items`, ignoring case); `WorkItems.EnsurePage` creates `items`
    (`# items\n`) and the page (`# <n>\n`) when missing, refusing a sensitive top-level `items` with nothing written.
    `WorkItemView.Build(index, store, todos, calendar, feed, repositories, ICommitLog, n)` never throws:
    `Notes`, `OpenTodos`/`DoneTodos` (`todos.json` texts; job 361: `DoneTodos` through `ListAllDone`, plus `ArchiveUnreadable`), `People` (resolved through `Aliases()`, count desc, then
    name), `Meetings` (files plus cached feed, no download, latest first; job 632 removed `Hours`),
    `Commits` (repo folder name, hash, date, subject; newest first) and the flags `IndexUnreadable`,
    `TodosUnreadable`, `CommitsKind` (`NotSetUp`/`GitMissing`/`Read`),
    `FailedRepos`. `GitCommitLog` runs `git --no-pager -c core.fsmonitor=false -C <folder> log --all --no-color -F
    --grep=#<n> -n 500 --format=...` through `ArgumentList` (no shell), `GIT_TERMINAL_PROMPT=0`, a 10 s timeout (killed)
    and a 1 MB output cap, re-checks each message with the parser and keeps at most 100 per repo; tests use
    `FakeCommitLog` (and one real temp repo in `GitCommitLogTests`). The repository folders are
    `"repositories":["<absolute folder>"]` in `settings.json` (`SettingsStore.ReadRepositories`/`SaveRepositories`,
    `Repositories.CheckAdd`: trimmed, absolute, at most 400 chars, existing, distinct ignoring case, at most 20; other
    properties kept, a broken file never overwritten). Desktop: `ItemPanel` sits above `LinksPanel` on `items/<n>` with
    `Notes` (`RequestOpen`), `Open todos`, `Done todos`, `People` (`OpenMention`), `Meetings` and
    `Commits` (date, repo, 7-char hash, subject), each only with rows; grey `Set repository folders in Settings to see commits.`, `No notes, todos or meetings mention #<n>.`; red
    `Can't read the mentions.`, `Can't read the todos.`, `Can't read the todo archive.`, `Can't run git, so
    no commits.`, `Can't read commits in <repo>.` and `Can't read settings.json.`; the `PersonPanel` read-only, `indexGate`, reload and stale-result
    rules (`DesktopState.Item(n)`). Job 992: with the Azure DevOps setting on, its first line is the item's Azure
    DevOps title, state and assignee or one grey line why not (docs/desktop-features.md, "Azure DevOps status").
    `DesktopActions.OpenItem(n)` and `AddRepository`/`RemoveRepository` (the Settings *Repository folders* section:
    text field + Add, Remove per row) are the writers. **Open from the command
    line:** `context item <n>` prints `Item #<n>`, `Notes`, `Todos`, `People`, `Meetings`, `Commits` (every
    heading always; not set up `- No repository folders set.`; read errors on stderr, exit
    1, the rest printed, `Can't read todos-archive.json.` after `Can't read todos.json.`; archived done todos are `done` rows; a bad or second number is a usage error before the folder is read); `--json` writes
    `{item,notes,todos,people,meetings,commits}` (see `CliJsonTests`). `--open` (not with `--json`) ensures the
    page (`Created items/<n>.`), writes `<root>/.desktop/open-request` (`item <n>\n`, `PrivateFile` temp + move,
    `0600`, folder `0700`; never a path) and, when `<root>/.desktop/running.lock` can be opened (no desktop holds it),
    calls `IDesktopLauncher` (`ProcessDesktopLauncher`: macOS `open -b com.nothisisnotdaniel.context`, Windows the
    installed `%LOCALAPPDATA%\ContextDesktop\current\Context.Desktop.exe`, else unsupported; failure `Can't start the
    desktop app.`, exit 1, the request stays), then `Opened #<n>.`. The desktop's `Program.cs` holds the lock open
    (`PrivateFile.OpenLock`) while it runs, and `OpenRequestWatcher` (one non-recursive watcher on `.desktop`, also at
    start) takes each request through `DesktopRequest.TryTake` (at most 64 bytes through `BoundedFile`, deleted, only
    exactly `item <n>` raises `ItemRequested`), then `DesktopActions.OpenRequestedItem` offers the page
    (`DesktopState.OfferItemPage`/`TakeItemPage`) and `Main` opens it through `RequestOpen` (unsaved text saved first,
    else the discard dialog). **Second copy** (job 315): `DesktopStartup.Begin(root, crashLog, isWindows, allowForeground)` (called by
    `Program.cs` right after the crash log is built, before anything else) takes the lock first and returns
    `DesktopStart(Lock, Hint, HandOver)`: taken, it calls `CrashLog.Begin()`; held by another holder (`IOException`), it
    never touches the session (no hint, no `unclean-exit` log), and on Windows writes the show request
    (`DesktopRequest.WriteShow`: `show\n`, same temp + move) and hands over, so `Main` returns at once (no window, no
    `End()`); elsewhere the copy runs as before; can't be made (folder or access), no lock and `Begin()` as before;
    never throws. The lock is held until `Main` exits. `DesktopRequest.IsShow` accepts exactly `show` (optional final
    `\n`/`\r\n`), `TryTake(root, out item, out show)` tells it apart, and the watcher raises `ShowRequested`, which
    `Program.cs` turns into `FrontRaise.Bring(front)` (job 518): inside one `Invoke` on the window's thread it calls
    `Restore()` when `IsMinimized` is true at that request (read fresh every time), then `Raise()`, and `Flash()` when
    the raise is refused; every exception is caught there, so none reaches the watcher's pool thread. `front` is an
    `IFrontWindow`: on Windows `WindowsFrontWindow` (user32 `IsIconic`, `ShowWindow(SW_RESTORE)`,
    `SetForegroundWindow`, true only when `GetForegroundWindow` is then this window, and `FlashWindowEx` with
    `FLASHW_TRAY | FLASHW_TIMERNOFG`, which flashes the taskbar button until the window comes to the front), elsewhere
    `PhotinoFrontWindow` (job 315's calls: `SetMinimized(false)` when `Minimized`, `SetTopMost` on and off; never
    flashes). So that Windows lets the raise through, on Windows the copy that takes the lock writes its process id to
    `<root>/.desktop/primary.pid` (`DesktopRequest.WritePrimary`: `<pid>\n` ASCII, same temp + move, `0600`; a failure
    is ignored), and a second copy reads it (`DesktopRequest.ReadPrimary`: at most 64 bytes through `BoundedFile`, only
    a plain positive decimal `int` with an optional final `\n`/`\r\n`, else null, never throws) and calls the hook
    (`WindowsFrontWindow.AllowForeground`, `AllowSetForegroundWindow`) with it before it writes `show\n`; no valid pid,
    no call, and a throwing hook still hands over. Off Windows neither the file nor the hook is used. Tests wait on the watcher's `Processed` count with a bounded `SpinWait`, after raising the event on a fake
    watch (job 570, see [Watcher tests](release.md#hang-timeout)). A show request that comes less than 1 s
    (`OpenRequestWatcher.ShowQuietTime`, measured on the monotonic `Environment.TickCount64`) after the last handled
    show is still deleted and counted but dropped, raising no `ShowRequested`, and it does not restart the quiet time
    (job 973); item requests are not throttled. The OS watch can go live seconds after `Start()` (macOS FSEvents under
    load drops the writes made before that, job 570), so after its first scan the watcher writes the empty live probe
    `<root>/.desktop/live-probe` (job 978, `DesktopRequest.WriteProbe`: same temp + move, `0600`; its content is never
    read and `TryTake` never looks at it) and writes it again every 2 s (`ProbeInterval`). The first Created, Changed
    or Renamed event that names `live-probe` marks the watch live (`Live`), deletes the probe, stops the timer and
    scans `.desktop` once more, so a request written in that gap is still handled; events of other files never count.
    When no probe event comes, the tick after the 15th write (`ProbeTries`) scans once more anyway, deletes the probe
    and stops. A probe that can't be written is ignored, and `Dispose()` stops the timer and deletes the probe. Every
    scan takes the request through `TryTake` under the watcher's lock, which deletes it, so a request that both the
    second scan and its own event see is handled once. A watch whose start throws is disposed, not kept, in all three
    watchers (`FolderWatch.Start()` itself disposes its `FileSystemWatcher` and rethrows), and `DataWatcher` catches a
    refresh that throws on its timer thread and then keeps no refresh task, so `Quiet` never waits on an older one.
  - **Attributes and page types:** (job 157) `AttributeParser.Parse` finds `key:: value` lines outside fences (key at
    column 0: a letter, then letters, digits, `-`, `_`, at most 50, lower-cased invariant, directly followed by `::`;
    value trimmed, whitespace runs one space, 1 to 400 chars, so `role::` is no attribute); a key may repeat, pairs
    are distinct by key and `ValueKey` (exactly one `[[Target]]` gives the trimmed target; lower-cased), first
    spelling kept. `NormalizeKey` checks a typed key. `PageTypes.Load(store)` gives the built-ins `organization` (no
    attributes) and `person` (`aliases`, `affiliation`, `role`), each replaced by a direct subpage of the top-level `types`
    (ignoring case) of that title; its `attribute::` lines (valid keys, distinct) are the attributes. A sensitive
    `types` reads no type page; an unreadable one is skipped; never throws. `TypesOf` reads `type::` values, a person
    page without one is `person`. `FindView.Build(index, store, key, value)` (`Found`, `NoMatches`, `InvalidQuery`
    without reading, `IndexUnreadable`) syncs and lists the matching notes sorted ignoring case then ordinal;
    `type person` also lists untyped person pages. An attribute value `[[X]]` is a note link through the link parser.
    `affiliation::` (job 332, `ParserVersion` 16) is a list: `Sync` stores one `note_attributes` row per
    `AttributeParser.ListParts` part (split at `,` outside `[[...]]`, collapsed, empties dropped), each `value_key` once
    per note, first spelling kept; other keys are never split.
    The command line has `context find <attribute> <value...>`; the desktop `/find` and the type pages.
  - **Full-text search** (job 170, `SearchView.cs`): `SearchView.Build(index, store, text)` trims the text; under
    `MinQueryLength` (3) is `TooShort`, over `MaxQueryLength` (200) `TooLong`, both without opening the index; else
    `Sync`, `TagIndex.Search` (the trigram match is only a pre-filter), and per row the first line (split at `\n`, a
    trailing `\r` dropped) containing the query by `OrdinalIgnoreCase` as `SearchHit(Note, LineNumber, Line)` (1-based; job 285 adds `MatchStart`, the match's index in `Line`, `Types`,
    `PageTypes.TypesOf` of the body, and `Modified`, the `store.List()` last-write time converted to UTC, null when not
    listed); a
    row with no such line is dropped (so no match across lines). Hits sorted by note ignoring case, then ordinal;
    `TagIndexException` gives `IndexUnreadable`; kinds `Found`, `NoMatches`. The command line has `context search
    <text...>`, the desktop `/search` (`SearchPanel`). Out of scope: sensitive notes, todos, calendar, ranking,
    highlighting, fuzzy/stemmed search, diacritic folding.
    **Work items and dates** (job 379): `SearchView.Build(index, store, text, from?, to?, zone)` (the
    old overload passes no range, UTC). `from > to` is `InvalidRange` before anything is read. A trimmed text
    that is exactly `#<n>` or, since job 1019, `AB#<n>` (`AB` in any case; `SearchView.IsWorkItemQuery`, which is
    `WorkItemParser.TryParseReference`) skips the length rules:
    the notes are `TagIndex.NotesWithItem(n)` (bodies through `TagIndex.TextsOf`, by rowid via `note_text_rows`, the
    name a bound parameter), each hit the first line outside fences where `WorkItemParser.FirstLineWith` finds `#n`,
    `MatchStart` at that `#`. With a range, notes whose `Modified` date in `zone` is outside it, or with no `Modified`,
    are dropped. Only notes are hits (job 632). `SavedSearches.IsValidQuery` accepts a lone `#<n>` or `AB#<n>`
    (job 1019).
    **Tag filters** (job 207, `TagFilter.cs`): `TagFilter.IsTagFilter(text)` is true when the trimmed text starts with
    `#` or with `AB#` (any case) + a digit, both also after `not` + whitespace (ignoring case); `TagFilter.TryParse`
    reads `term (and term)*`, a term an optional `not` and one tag written as in notes (`#tag` or `#[tag with
    spaces]`, letter first, so `#1234` is not a tag; normalized by `TagIndex.NormalizeTag`) or, since job 1019, one
    work item number (`#<n>` or `AB#<n>`, `WorkItemParser.TryParseReference`), as in `#1234 and #work` or
    `#1234 and not #done`; `and`/`not` ignoring case, at least one term without `not` (tag or number); `or`,
    parentheses, bare words and invalid tags or numbers (`#0123`, 10 digits, `#1abc`) fail. The 3-out overload gives
    only the tags, the 5-out one the item numbers too. `TagFilterView.Build(index, store, text)`: over 200 chars
    (trimmed) `TooLong`, then `Invalid`, both without opening the index; else `Sync`, then `NoteTags()` and `NotesWithItem(n)`
    per number matched in memory (every included tag and item, no excluded one; a note without tags can match a
    number; no user text reaches SQL), notes sorted ignoring case then ordinal; kinds `Found`,
    `NoMatches`, `IndexUnreadable` (a `TagIndexException`). Sensitive notes are never indexed, so never listed. Desktop
    only (`SearchPanel`, saved searches). A saved text that starts with `#` or `not #` must parse; one that starts with
    `AB#<n>` but doesn't parse (`AB#12 review`) stays valid (`TagFilter.StartsWithHash`), because it could be saved as
    full text before job 1019 and one invalid entry makes the whole `savedSearches` unreadable.
  - **Decision log** (job 180, rewritten by jobs 343 and 349; job 1110 added `?d` questions and changed the numbering,
    see Open questions below; `DecisionParser.cs`, `DecisionNumbers.cs`,
    `DecisionFolder.cs`, `DecisionNumbering.cs`, `DecisionMigration.cs`, `DecisionsView.cs`): a decision is a paragraph
    that starts with a `!d` marker, numbered only by the app. **Grammar** (`DecisionParser.Markers`, same positions as
    job 343: optional BOM, spaces or tabs, an optional `-`, `*` or `+` plus one space; in the head region, with a list
    marker, or after a blank, heading or fence line): `!d` followed by a space, a tab or the line end (`!done`, `!dx`,
    `!D`, a mid-paragraph `!d` are none; `#!d…` at a paragraph start is a reference). An optional token right after
    `!d ` is `<p>-<n>` (`p` 4 chars of `DecisionFolder.Alphabet`, `0-9a-z` minus `i l o u`, any case, stored lower) or a
    plain `<n>` (1-9 digits, no leading 0; after a prefix leading zeros are read and kept, job 1110), each followed by a
    space, a tab or the line end. The paragraph and `Text` rules (`TagParser.Collapse`, `MaxTextLength` 1000,
    `Headline`) are job 343's; `ParsedDecision(Line, Prefix, Number, Text, MarkerIndex, TokenIndex, TokenLength)`
    (`Bare`, `Plain`, `Token`, `MarkerEnd`). `LegacyMarkers` reads job 343's `#!d<n>`/bare `#!d` markers for the
    migration only. **References** (`References`): `#!d<n>` (own prefix) and `#!d<p>-<n>` at a line start or after
    whitespace, outside fences and code spans, not followed by a letter, digit, `-`, `_` or `#`, as
    `DecisionRef(Prefix?, Number)`, distinct in first-seen order. `TryParseReference` reads `1234`, `#!d1234`,
    `ab12-1234`, `#!dab12-1234` (any case); `Label(prefix, n)` gives `1234`/`ab12-1234`, `Format(prefix, n)`
    `#!d…`. **Folder id** (`DecisionFolder`): `<root>/decision-folder.json` `{"prefix":"<4 chars>","guid":"<guid>",
    "migrated":false}`; `Load(root, randomBelow, newGuid)` reads it or, when missing, creates it (`PrivateFile`,
    `CreateNew`, `0600`; a racing create is read back); `Read` never creates; over 64 KiB, bad JSON, a bad prefix or
    GUID is `null` and the file is never rewritten (a good one only for `migrated`, a new prefix or a joined pair). The
    desktop reads it again for each numbering, since another process may have changed the prefix, and shows the red
    `p.decision-folder-unreadable` (`role="alert"`) `Can't read decision-folder.json. Decisions are not numbered.`; the
    CLI loads it for `decisions` and before numbering. **Folder line**: a note's first `decision-folder:: <guid>` line
    names its folder (`NoteGuid`; a value that is no GUID counts as another folder's, `IsForeign`); `WithFolderLine`
    adds it, only to a note without one, after a leading ATX title, else as line 1, with the note's
    ending. **Numbering** (`DecisionNumbers.Apply(text, folder, owns, keeps, decided, next)`, pure): every bare marker
    gets `!d <own prefix>-<n>` in document order from one `next(count)` call; a plain number and an own token `keeps`
    refuses are replaced in place (a plain number typed after `!d ` is the token, so `!d 3 people hired` becomes `!d
    ab12-<n> people hired` and the `3` is gone); a repeat of an own token with the same text is one decision, with
    another text it is renumbered; then the folder line is added when own-prefix decisions are left and the note has
    none; another graph's token stays as written; no numbers left keeps the markers (`Unnumbered`). `DecisionEdits(Text,
    Set, Folder)` (`Set` per marker `DecisionSet(Index, Old, New)`, `Reclosed`, `Changed`, `Noteworthy`).
    `DecisionNumbering.Number` (Core, under the caller's lock): `Sync`, keeps an own token that this note owns or whose
    owner's paragraph has exactly this text (a copy), reserves through `DecisionLedger.Reserve(count, taken)` (only the
    migration still calls `ReserveDecisionNumbers`; one `BEGIN IMMEDIATE` transaction, one shared counter for every
    prefix: the first free run above it, stepping over the own prefix's numbers in use and `taken`; never reused; none
    left: `null`); `null` on any failure, over `MaxNoteBytes`, or nothing to tell. `NumberWritten(index, store, folder,
    name[, out numbered])` numbers a note after a write that was not a save (`ReadForEdit`, then `SaveIfUnchanged`); the
    overload with `Func<DecisionFolder?>` asks for the folder only when the note holds a marker. **Ownership and
    copies**: `Sync` keys each row by `(prefix, number)` and `AssignDecisionOwners` gives an unowned key to the holder
    with the oldest stored write (then name); the same key with the same text in other notes are copies
    (`Decision.Places`, no marker stripped), with another text it is renumbered there on the next save. **Clash**
    (`decision_folders`): a note with a foreign `decision-folder::` GUID whose markers use an own prefix, a pair that is
    not `joined`, gives that GUID a random alias (unlike the own prefix and every stored prefix and alias) once; its
    decisions are keyed as `<alias>-<n>` and those markers are never changed. `Main` shows grey `p.decision-clash`
    (`role="status"`) `Notes from another folder also use the decision prefix <p>. Here they show as <alias>.` with
    `Dismiss`, once per GUID (`DesktopState.TakeDecisionClashes` sets `warned` through `MarkDecisionFolderWarned`). It
    reads them off the dispatcher and nothing waits for it, only while `DesktopState.DecisionClashesDue`
    (`TagIndex.HasUnwarnedDecisionFolders`, an in-memory flag the last `Sync`, `DecisionFolderAliases` or
    `MarkDecisionFolderWarned` set; `Program` calls `CheckDecisionClashes` after the migration, so a clash another
    process stored counts) is true, so a start or state change without a clash reads nothing. **Migration**
    (`DecisionMigration.Run`, `Program.cs` calls `DesktopActions.MigrateDecisions` after `ConvertTodoMarkers`, before
    the first numbering): unless `migrated`, every readable plain note with a legacy marker and no foreign GUID gets
    `#!d<n>` -> `!d <prefix>-<n>`, bare `#!d` -> `!d <prefix>-<fresh n>` and the folder line, its old bytes kept as a
    history version first (`SaveIfUnchanged(..., history)`); references stay. Another folder's, oversized or unreadable
    notes count as done; with no failure (a write, the history, a change in between, a note not strict UTF-8) the file
    is marked migrated, else the next start runs again. **Write paths**: `DesktopState.NumberDecisions` (under
    `indexGate`) for `SaveNote`/`RestoreVersion`, `NoteToday`, `TriageAppend`, `TriageToNote`, the briefing, the link
    rewrites of `RenameNote` and merge (`Numbered`); `DesktopState.NumberWritten` after capture, import and the day's
    end (job 351: `DecisionNumbering.NumberWritten` takes a required `NoteHistory` and keeps the previous bytes as a
    version before its write; a failed keep returns `false` and writes nothing; `TriageAppend` onto an existing note
    passes `HistoryStore` only when `Numbered` changed the appended text); both keep `DecisionNumbersRanOut` (red
    `p.decision-notice`, `role="alert"`, while set), and `NoteEditor`
    shows `Saved[ <name>]. <DesktopActions.DecisionNoticeText>` in red after a save with unnumbered markers. The CLI
    numbers after `capture`, `dayend`, `new` and `import` (only when `decision-folder.json` reads fine; a failure leaves
    the text, exit code unchanged; job 351: the numbering write keeps a version in `.history/` through a
    `NoteHistory(session.Notes, now().ToUniversalTime)`). Sensitive notes never number. Rename and Move call
    `MoveDecisionOwners`. **View**:
    `DecisionsView.TryNormalizeTag`; `Build(index, store, tag, zone)` as job 343 (`InvalidTag` without opening the
    index; `Date` the title's leading `yyyy-MM-dd`, else the last write day in `zone`; `People` resolved through
    `Aliases()`; sorted by date descending, note, line), each `Decision` with `Label` (`1234` own, `ab12-1234` other or
    an alias), `Reference` (`#!d` + label) and `Places`; `Find(index, store, DecisionRef, zone)` gives the one owned
    decision (`LabelOf(prefix, n, own)`). Sensitive notes never appear. The editor mirrors the parser in
    `editor/src/decisions.js` (see Page editor).
  - **Open questions** (job 1110; `DecisionOptions.cs`, `DecisionNumberFile.cs`, `DecisionLedger.cs`): `?d` marks an
    open question with the grammar, numbering, ownership and references of `!d`; `ParsedDecision.Open` tells them apart.
    Changing `?d` to `!d` decides it, and it keeps its number, so `#!d<ref>` works before and after (record 748). **Not
    reopened** (record 749): a `?d` on an own number that was saved as decided becomes `!d` on every numbering write
    (`Reclosed`), and until then the index counts it as decided. **Options** (`DecisionOptions.Read`): the top-level
    items of the bulleted list (`-`, `*` or `+`, not `1.`) right after the question, or the items one level below a
    question that is a list item; `- + x` below an option is a pro, `- - x` a con. At most 20 options, 20 pros and 20
    cons each and 500 characters per text;
    `More` says that something was left out. `DecisionsView` has `Questions` beside `Decisions`; the command line lists
    decisions only. **Decided in the desktop app** (job 1125; `DecisionAnswer.cs`, pure text edits): the question's
    paragraph becomes one line, `!d <token> <question><sep><answer>[, because <reason>]`; `<sep>` is `: `, or one space
    after a question that ends in `?`, `!`, `.` or `:`, and the answer is the option's text or `No longer needed`.
    Marker, indent, token and Markdown stay as written, the lines of a longer question are joined with one space, and
    every byte outside the paragraph stays: this write numbers nothing and adds no folder line. **Add option** inserts
    `- <title>`, `  - + <pro>`, `  - - <con>` and, for a typed reason, the plain sub-item `  - Reason: <reason>` below
    the last option, with that list's marker and indent, or starts a list right after the question. The limits above
    apply to what is typed (a reason too), and the edited text is read again: unless it holds exactly the old options
    plus the new one, and every other marker as before, nothing is written. **Sent to Verdict** (job 1136) and
    **decided in Verdict** (job 1138, written as one `!d` line after a click): see [verdict.md](verdict.md).
    **Numbers that outlive the index** (`decision-numbers.json` in the data folder):
    `{"prefix","high","used","decided"}`, the counter, the numbers in use above it and the decided numbers per prefix,
    at most 8 MiB. It is written before the note, under one `TagIndex.InLedger` transaction (`DecisionLedger`) with
    `decision_counter` and `decision_numbers`, so a number is not given again after its note, `context.db` or the file
    is gone. A file that can't be read or written is left as it is, nothing is numbered, and the red
    `p.decision-numbers-unreadable` says `Can't read decision-numbers.json. Decisions are not numbered.` A number that
    another program typed and deleted again before the file was next written is known to `context.db` only. **New
    prefix** (`DecisionLedger.TakeNewPrefix`): when neither the file nor the index knows the counter of the folder's
    prefix (after a restore, or when both are gone), and before numbering in a note of a graph that clashes with it, the
    folder takes a prefix unlike every one it can see. The GUID and the notes stay, and the old prefix joins `earlier`
    in `decision-folder.json`. What has an earlier prefix stays listed, linkable and decidable and shows as `ab12-42`; a
    plain `#!d42` means the current prefix's 42, else the newest earlier one's. `DecisionNumbering.Start` does this at
    desktop start, `EnsureFolder` before a command line numbering. **Several graphs in one note**: whose a marker is
    goes by its prefix, not by the folder line, and new markers always get the own prefix. The exception is a clash
    (above). A pair (line GUID, prefix) joins `joined` in `decision-folder.json` when the app numbers in such a note or
    an own marker is pasted into it. Limit: once a pair is joined, a marker which that graph wrote with the same prefix
    can't be told from an own one, so one number can then stand for two decisions, and a save can renumber the other
    graph's marker or turn its `?d` into `!d`. It takes two graphs that drew the same prefix without meeting.
    `decision-folder.json` holds at most 64 KiB; an entry that would pass it is refused and nothing is numbered.
  - **Glossary** (job 380, `GlossaryParser.cs`, `GlossaryView.cs`): `GlossaryParser.Parse` finds `Term:: meaning` lines
    outside fences: column 0 an upper-case letter (`char.IsUpper`, so lower-case attribute keys never count), the text
    before the first `::` not ending in whitespace and, collapsed, 1 to 100 chars without a backtick, `[`, `]` or `#`;
    the rest trimmed and collapsed, 1 to 400 chars; distinct by upper-invariant term and meaning, first spelling kept,
    `Line` 0-based. `AttributeParser` is unchanged, so `API:: x` near the top still shows in the attribute box.
    `note_glossary(note, line, term, term_key, meaning)` (primary key `(note, line)`, `term_key` = `GlossaryParser.Key`,
    the upper-invariant term) is written and pruned like `note_decisions`; `TagIndex.Glossary()` reads it for notes with a
    stored time. `GlossaryView.Build(index, store, filter)` (`Found`, `Empty`, `NoMatches`, `TooLong` over 200 trimmed
    chars without opening the index, `IndexUnreadable`): one `GlossaryTerm` per `term_key` (the first meaning's
    spelling), meanings by note ignoring case, then ordinal, then line, terms ignoring case, then ordinal;
    `Narrow(view, filter)` is the pure in-memory filter (term or any meaning contains the trimmed filter, ignoring
    case; all meanings kept). Desktop: `GlossaryPanel` (`section.page.glossary-panel`, `Page.Glossary`, palette
    `/glossary [filter]`) loads `DesktopState.Glossary("")` once and on `State.Changed`, and narrows while typing in
    `input.glossary-filter` (no index read); `dl.glossary-rows` with `dt.glossary-term` and one `dd.glossary-meaning`
    (text plus a `note-button` to `RequestOpen`) per meaning, at most 200 terms then grey `… <n> more`; grey
    `Loading…`, `No terms yet. Write Term:: meaning in a note.`, `No terms match "<filter>".`, red
    `Can't read the glossary.`. The editor: `NoteEditor` calls `DesktopState.GlossaryTitles(sync: !Sensitive)` after
    each decision-title load and passes at most 500 `[term, title]` pairs (longest first; title one
    `<meaning> (<shown note title>)` line per meaning, at most 20, then `… <n> more`, all through `OneLine`/`NoteName`)
    to `ContextEditor.setGlossary`; `editor/src/glossary.js` (DOM-free, `glossaryMatches` test hook) matches them
    case-sensitive, whole-word, left to right, longest first, and `view.js`'s glossary plugin draws
    `span.glossary-term` decorations with the native `title`, skipping code blocks and code marks; the meta
    transaction is out of history, so text, dirty state and undo stay. Test hooks `glossaryDecorationsJson`,
    `glossaryMetaJson`.
  - **Similar notes** (job 268, `SimilarNotes.cs`): `SimilarNotes.TitleKey(name)` is the shown title's
    (`MeetingNote.ShownTitle`: the last segment, for a meeting note its title and date) letter-or-digit runs,
    lower-cased invariant, joined by one space. `TitleMatch(a, b)`: no letter in either key is
    `None`; equal keys `Same`; keys equal once digits are removed (and different) `None`; a key under 5 characters
    `None`; else `Similar` when the banded `Distance` is at most 1 (shorter key under 10) or 2. Two
    meeting notes never pair as `Similar` (job 1065: `1:1 Ann` and `1:1 Jan` on one day). `Shingles(text)` are the
    distinct runs of 3 tokens (`Tokens`: letter-or-digit runs, lower-cased); `ContentScore` is the Jaccard index, null
    under `MinShingles` (10) or below `ContentThreshold` (0.5, inclusive). `Pairs` buckets titles by key length and
    finds content candidates through an inverted shingle index, skipping a shingle shared by more than
    `MaxShingleNotes` (50) notes. `TagIndex.NoteTexts()` (no parameters) reads every `note_text` row, so only plain,
    readable notes up to `MaxEditBytes` take part. `SimilarNotesView.Build(index, store)` (`Found`, `NoSimilar`,
    `IndexUnreadable`): `Sync`, one `NoteTexts()`, only `store.List()` names; each pair once with `First` before `Second`
    ignoring case, then ordinal; pairs with both reasons first, then score descending, then names. Desktop only.
    Job 963 caps the title pairs: each title key (with a letter) compares at most its first `MaxTitleKeyNotes` (50,
    declared right after `MaxShingleNotes`) notes, full names in `StringComparer.Ordinal` order, for equal keys and
    for the fuzzy neighbours (keys 1 or 2 characters longer) alike, so 200 `Meeting` notes give 1225 pairs, not
    19900; a merge removes a compared note and the next one moves into the 50 on the next load. A content pair of
    notes outside the compared ones keeps `TitleMatch` `None`. `SimilarNotes.CappedTitles(notes)` lists every key
    with more than 50 notes as `CappedTitle` (`Key`, `Title` the shown title of the first compared note, raw,
    `Count` all notes of the key; `ToString()` is the type name), ordered by key; `SimilarNotesView.Capped`
    holds them for `Found` and is empty otherwise.
  - **Tag board** (job 242, `BoardView.cs`): boards are set by hand in `settings.json` as
    `"boards":[{"tag":"launch","columns":["todo","doing","done"]}]` (`SettingsStore.ReadBoards`, `BoardSetting`; at most
    `MaxBoards` 50 boards and `MaxColumns` 12 columns; a column is ASCII letters, digits, `-` and `_`, a letter first, at
    most 40 characters, lower-cased, distinct; anything else throws `SettingsStoreException`; every write keeps
    `boards`). A card's column is its first `#status/<column>` token (`#status/` ASCII-case-insensitive, at line start
    or after whitespace, outside fences and code spans, the longest run of column characters, one of the board's
    columns; else plain text); `TagParser` is unchanged, so `#status/doing` is also the tag `status/doing`.
    `BoardView.Build(store, index, board)`: `Sync`, a note card per note with the tag (its token outside open todo
    lines) and a todo card per open note todo whose own text has the tag (its own token); sensitive and unreadable
    notes never appear; a `TagIndexException` is `Unreadable`. Columns in board order, led by No status (`Name` null)
    only when it has cards; cards by note ignoring case, then ordinal, the note card first, then by line.
    `BoardView.Move(store, card, column, history)` rewrites only the token's column (none: a final `#status/<col>`
    line, or ` #status/<col>` at the todo line's end) through `ReadForEdit`/`SaveIfUnchanged` (CRLF and BOM kept,
    a version kept): `Done`, `Unchanged` (own column, nothing written), `Changed` (the token's line is not as built,
    or the file changed), `Missing`, `Failed`.
