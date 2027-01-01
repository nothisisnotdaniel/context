# Views

Read this before you change the review view, the done log, the current view, the calendar folder or the Exchange link and its feed.

## Views

- **Views:**
  - **Review view (job 169):** `ReviewView.Build(notes, todos, calendar, feed, today)` in Core (`ReviewView.cs`) holds
    `From` (today-6) and `To` (today), the calendar's `Zone`, `ChangedNotes` (`ChangedNote`: name and last-write time
    converted to the zone; no sensitive notes; days From..To in the zone; newest first, then name ignoring case),
    `Done` (job 293: the done log's entries dated From..To, in `DoneLogView` order; `todos.json` done todos are no
    longer shown), `DoneLogUnreadable` (`Done` empty, the rest still filled), `Overdue` (open, due < today, `List`
    order), `TodosUnreadable` (only `Overdue` empty, the rest still filled), seven `ReviewDay`s today+1..today+7
    (`CalendarStore.Day` with the feed's events; `TimeText` as `CurrentView.Time`), and `Folder`,
    `UnreadableCalendarFiles` (each once), `Status`, `CachedAtUtc`, `Reason` like the current view. The feed is fetched
    once per build; it never opens `context.db`. `context review` prints it; the desktop's `ReviewPanel` (`/review`)
    draws it.
  - **Done log (job 293):** `DoneLog.cs` in Core. Every completed todo is appended to the ordinary note `done.md`
    (`DoneLog.NoteName` `done`, found in any case) as `DoneLog.Line(day, text, due)`: `- yyyy-MM-dd <text>` (text
    through `Inbox.Clean`, tags kept) plus ` (due yyyy-MM-dd)` when the todo had a due date. `DoneLog.Append(store,
    day, text, due)` shares the inbox capture's loop (`Inbox.AppendLine`: a missing note is created as `# done\n` plus
    the line, a missing final newline added first, every other byte kept, CRLF and BOM included, `MaxRetries` retries
    on a change on disk; a sealed `done.ctxs` ends as `ChangedOnDisk`) and returns `DoneLogResult` (`Appended`,
    `ChangedOnDisk`, `TooLarge`, `Failed`); it never throws (an internal overload takes a `beforeSave` hook for tests).
    `DoneLog.Read`/`Parse` take the lines outside fences that are `- yyyy-MM-dd <text>` with a real date as
    `DoneEntry(Date, Text, Due?, Line)`; a trailing ` (due <real date>)` with text before it is the due date.
    `DoneLogView.Build(store)` groups them into `DoneWeek(Monday, Entries)` (Monday to Sunday), newest week first,
    inside a week by date then line descending; `Unreadable` (no weeks) when the note can't be read. The desktop's
    `CompleteTodoNow`/`CompleteNoteTodoNow` append after a Done with the local day (`localNow`); a failed append keeps
    `ActionKind.Done` with `ActionReason.DoneLogLeft`, and `TodoPanel`/`MeetingTodosPanel` show the red
    `DesktopActions.DoneLogLeftText` `Done, but it couldn't be added to the done log.` (`BeforeDoneLogSave` is the
    test hook). CLI `todo done` (stored and note todos) appends after its Done; a failed append writes
    `Couldn't add it to the done log.` to stderr, exit 0. A todo that isn't completed appends nothing.
    `DoneLog.RemoveLastLine(store, line)` (job 1077, the desktop's Undo) takes a line out again only when it is still
    the note's last line and equal (ordinal), every other byte kept; `false` means nothing was written. `DonePanel`
    (`section.page.done-panel`, `Page.Done`, palette `/donelog`, argument ignored) draws `DesktopState.DoneWeeks()`
    (off the UI thread, never throws: on an error an unreadable view): `Done log`, the icon-only close button, an
    `h3.done-week` `Week of yyyy-MM-dd` per week, `li.done-entry` with the date, the one-line text and `due
    yyyy-MM-dd` when set (`app.css` lays the rows out like the review's todo rows); grey `Nothing done yet.` without entries, red `Can't read the done log.` when unreadable;
    it reloads on `State.Changed` (also when `done.md` changes on disk) keeping the shown rows. `done.md` is an
    ordinary note: it is listed, searched and indexed like any other.
  - **Journal (job 476):** palette `/journal` shows the days with content, newest first; see
    [journal.md](journal.md).
  - **Current view:** all relevant information for now: today's appointments, due todos and linked notes.
    `CurrentView.Build` in Core reads the data (including the untruncated appointments, the time text and the
    calendar's `Zone`, in which a front end shows the cache time); `context current` prints it as text; the desktop
    has no dashboard for it any more (job 216: `DesktopSnapshot.Current` feeds `/meeting <n>`'s numbering and the feed
    line in `DayAppointmentsPanel`). It holds the day (`Today`), the appointments, a `Due` list of every todo with
    `Due <= today` (date, text and `Overdue`; `DueTodo` has no number) and the linked notes. A todo links to notes
    through tags: `TagParser.Parse` on the text of each due todo (at run time, not stored), then
    `TagIndex.NotesWithTag` after `Sync`; each note once, sorted by name ignoring case, with its matching
    tags. Flags instead of exceptions: `TodosUnreadable` for a bad `todos.json` (the day and the appointments are
    still there) and `IndexUnreadable` for a bad `context.db` (the due todos are still there). With no appointment
    and nothing due the index is not synced. Order in both front ends: day, appointments, due todos, linked notes.
    **Meeting prep** (job 160, `MeetingPrep.cs`): `Related` (parallel to `Appointments`, same count and order) holds
    up to `MeetingPrep.MaxRelated` (3) `RelatedNote(Name, Tags, Words)` per appointment (the 3-argument `Related`; the
    overload with `int? max`, `null` uncapped, serves the desktop's appointment page, job 214). `MeetingPrep.Words(text)`:
    maximal `char.IsLetterOrDigit` runs, lower-cased invariant, without runs under 3 chars, digit-only runs and
    `StopWords` (English and German fillers such as `the`, `meeting`, `weekly`, `und`, `für`), each once. An
    appointment's words come from its `Title` and `Attendees` (never `Location`). A note matches through a tag when
    every `Words(tag)` (at least one) is an appointment word, and through a word of its `Title` (last segment). Ranked
    by `Tags.Count + Words.Count` descending, then name ignoring case, then ordinal. `Build` syncs once when there is
    an appointment or something due and reads the index through one `TagIndex.NoteTags()` (every `(note, tag)` row)
    plus `NoteStore.List()`, matching in memory (`TagIndex.Reads`, internal, counts `Run` calls for tests); only
    listed `.md` notes count, so sealed notes never appear. A bad `context.db` also empties every `Related` list.
    `context current` writes `related\t<name>\t<#tags then words>` after each appointment line and, with appointments,
    `Can't read context.db.` once on stderr (exit 1, after `Can't read todos.json.` when both). On the desktop the
    related notes show on the appointment page (job 214); the dashboard `CurrentPanel` that drew the rows, numbers
    and linked notes was removed in job 216.
  - **Calendar:** the user puts iCalendar files in `<root>/calendar/`. `CalendarStore(root, TimeZoneInfo)`
    reads only the top-level `*.ics` files (case-insensitive, no subfolders, never writes anything); a file over
    5 MB (`MaxFileBytes`) is not read. `Day(d)` returns a `CalendarDay`: the events whose local span overlaps
    `[d 00:00, d+1 00:00)` plus zero-length events starting on `d`, sorted all-day first, then start, then title
    (ordinal ignoring case), and the names of unreadable files (IO/access error, `FormatException`, too large).
    `IcsParser.Parse(text, zone)` scans linearly (no regexes): unfolds lines starting with space/tab, matches
    names ignoring case, unescapes `\n \N \, \; \\`, reads `SUMMARY`, `LOCATION`, `DTSTART`, `DTEND`, `STATUS`, `CLASS`, the `ORGANIZER`
    `CN` and the `ATTENDEE` `CN`/`ROLE` (job 483), and (job 986) the first `DESCRIPTION` only for `TeamsCall`, of each `VEVENT` (nested components like `VALARM` ignored). Date-times: `…Z` (UTC), `;TZID=` (unknown id = local),
    floating (local), `;VALUE=DATE` (all-day, `DTEND` exclusive). No `DTEND`: ends at start (all-day: one day).
    Each property's first line wins, `STATUS` too (job 942: a later `STATUS` line no longer overrides the first).
    Zone lookups (job 942): every `Parse(text, zone)`, `Parse(text, zone, day)` and `HistoryStarts` call has its
    own cache keyed by the trimmed `TZID` (ordinal; unknown ids stored as misses), so each distinct `TZID` is looked
    up, and an unknown one throws and is caught, once per call; nothing is cached across calls. Internal overloads
    take the raw lookup (`Func<string, TimeZoneInfo>`, default `TimeZoneInfo.FindSystemTimeZoneById`) as a test
    seam; only its not-found, invalid-zone and argument errors mean local time, any other exception leaves `Parse`.
    Skips `STATUS:CANCELLED`, private events (job 227: `PRIVATE` or `CONFIDENTIAL`, trimmed, ignoring case, on any
    `CLASS` line; always on, no setting, so they never reach the sidebar, `/meeting`, `context current`, review or
    person pages; `calendar-link.ics` stays as received), missing/invalid `DTSTART`, end before start. No `BEGIN:VCALENDAR` throws
    `FormatException`. **Recurring events** (job 162): `IcsParser.Parse(text, zone, day)` (used by `Day` and for the
    feed in `CurrentView`) also reads `UID` (job 287: `Appointment.Uid` on every occurrence and override, and from
    `Parse(text, zone)` too; Outlook's is `outlook:` + `GlobalAppointmentID`; not part of `Equals`/`GetHashCode`), `RRULE`, `RDATE`, `EXDATE`, `RECURRENCE-ID` and returns every occurrence
    touching `day` (the `Overlaps` rule); `Parse(text, zone)` (`All`, `PersonView`, the feed check) still gives one
    entry per `VEVENT`, its `DTSTART`, and (job 1115) leaves out an event with `RECURRENCE-ID` whose `UID` belongs to
    a private series, even without a `CLASS` of its own. `RecurrenceRule` (`Recurrence.cs`, day
    numbers only, so no `DateTime` overflow) supports `FREQ=DAILY|WEEKLY|MONTHLY|YEARLY`, `INTERVAL`,
    `COUNT` (DTSTART counts, excluded dates too),
    `UNTIL` (inclusive; date, floating or `…Z`), `BYDAY` (weekly list with `WKST`, monthly/yearly ordinals, daily
    filter), `BYMONTHDAY` (negative too), `BYMONTH`; DTSTART is always the first occurrence. Any other part
    (`BYSETPOS`, `BYWEEKNO`, `BYYEARDAY`, `BYHOUR`/`BYMINUTE`/`BYSECOND`, other `FREQ`), a bad value, `COUNT` with
    `UNTIL` or several `RRULE`s drop only the rule's occurrences. Occurrences keep DTSTART's wall clock in its zone
    and the event's duration, then are converted. `RDATE` adds (no duplicates; `PERIOD` ignored), `EXDATE` removes
    (a date value, or any value on an all-day event, removes that local day); an event with `RECURRENCE-ID` and the
    same `UID` replaces the occurrence starting then (cancelled or private: only removes); a cancelled series shows none
    of its own occurrences but shows each override that is not cancelled itself (no `STATUS` counts as not cancelled;
    job 944); a private series and its overrides show nothing. Bounds: without `COUNT` the rule skips ahead to the day;
    at most `RecurrenceRule.MaxPeriodsPerEvent`
    (50,000) periods per event and `RecurrenceBudget.StepsPerParse` (1,000,000) steps per `Parse`, after which events
    show only DTSTART and `RDATE`s. `CalendarStoreTests.Day_HostileRules_FastAndReadable` bounds a hostile 5 MB file
    at 1,000,000 counted steps (`RecurrenceBudget.Used`), a number of its own and not `StepsPerParse`, and measures no
    time (job 1167); only tests pass `Parse` a budget. **Month counts** (job 1171): `CalendarStore.Counts(first, days, cached)` gives the
    number of appointments per day, for each day as many as `Day` lists from the files and the feed's cached text. It
    parses each text once through `IcsParser.Range(text, zone, first, last)` (lazy; the day `Parse` is its one-day case),
    with one budget and the 50,000 periods per event for the whole range, so after a used-up budget the later
    occurrences are missing there too. A file over 5 MB or an unreadable text counts nothing. Not supported: `VTIMEZONE`, `EXRULE`,
    `RANGE=THISANDFUTURE`, occurrences on person pages. The current view shows each appointment with its time
    text (`CurrentView.TimeText`: `all day` or `HH:mm-HH:mm`, `…` for a side outside today, `[d 00:00, d+1 00:00)`,
    so an end at the next midnight shows as `…` too, job 942), its one-line summary or `(no title)` and its
    one-line location; with none, `No appointments today. Put .ics files in <root>/calendar …`; then
    `Can't read calendar/<file>` per unreadable file (`calendar/` alone if the folder can't be listed; on the command line these lines go to stderr).
  - **Exchange link:** the desktop's settings page (see Settings) saves a published Outlook/Exchange ICS link,
    shows it masked with the last download time and removes it together with the cache; the command line has no
    command for it. `CalendarLinkView.Run(link, feed, argument)` in Core acts (a link saves it, a blank argument
    shows it, `off` removes the link and the cache) and returns a kind plus the masked link only.
    The link is a **bearer secret**: `CalendarLink(root)` keeps it in `<root>/calendar-link.txt`
    (one line, temp file `.calendar-link.txt.<32 hex>.tmp` + move, mode `0600` off Windows; after a successful
    save `Set` deletes temp files a crash left behind, job 942: only regular files directly in the root whose whole
    name is `.calendar-link.txt.` + 32 lowercase hex digits + `.tmp`, ordinal; folders, links and other reparse
    points are skipped, nothing recurses, and every enumerate or delete error is ignored; nothing is cleaned at
    start-up or on `Clear`) and it is only ever shown as `CalendarLink.Mask`
    (`https://<host>/…`); never echo it, put it in another file or render an exception message that could hold
    it. `CalendarLink.Validate`: absolute `https` or `webcal` (stored as `https`), a host, no user-info (not even
    `@`), no whitespace. `CalendarFeed(root, link, HttpMessageHandler, utcNow, timeout?,
    findSystemZone?)` (the last one is the parser's zone-lookup seam, for tests) `Fetch()` never throws:
    `NotConfigured` (no request), the cache `<root>/calendar-link.ics` when younger than 5 min (no request), else
    one GET (10 s timeout, final URI must be `https`, 2xx, at most `CalendarStore.MaxFileBytes` by
    `Content-Length` and streamed bytes, must parse with `IcsParser`: any parser error except a fatal one,
    `ParserFailure.IsRecoverable`, is `not a calendar`, job 942) that replaces the cache atomically and
    stamps its last-write time with `utcNow` (`Fresh`). Failures keep the cache untouched: `Stale` with it, or
    `Failed`; the reason is a fixed text (`timed out`, `network error`, `HTTP <code>`, `not HTTPS`, `over 5 MB`,
    `not a calendar`, `can't read calendar-link.txt`). The current view merges the feed's events through
    `CalendarStore.Day(d, extra)`; the front ends add `Exchange calendar offline, showing the copy
    from …` (Stale) or `Can't download the Exchange calendar (<reason>).` (Failed; stderr and exit code 1 on the
    command line). Recurring
    feed meetings show on every occurrence (see Recurring events). Tests use
    `FakeHttpHandler` and never touch the network; feed tests take their timeout from
    `CalendarFeedTests.TimeoutFor` (100 ms only with `FakeHttpHandler.Hang()`, 30 s for every handler that answers).
