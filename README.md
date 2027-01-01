# Context

A personal app for keeping notes, todos and the day's appointments in one place, with a desktop app and a
scriptable command-line tool, `context`.
The desktop app shows the Context icon (a black book with a magenta bookmark and a white page slot, on a white
rounded tile) in the window, the Dock, the taskbar and the Windows installer; the artwork and how the icon files are made are in
`src/Context.Desktop/Assets/`.
Every package and tool Context uses or ships, with its licence, is listed in [DEPENDENCIES.md](DEPENDENCIES.md).

## Installing the desktop app

Get the app from the [latest release](https://github.com/nothisisnotdaniel/context/releases/latest). Releases marked
as pre-release are test builds. The app isn't signed yet, because signing costs money, so your computer warns you
the first time you open it.

### 1. Download one file

`<version>` stands for the version number, such as `1.2.3`. On a Mac, if your Downloads folder already holds an older
`Context.app`, move it out before you download, so the new app keeps that name.

- **Mac with an Apple chip:** `Context-<version>-osx-arm64.zip`
- **Mac with an Intel chip:** `Context-<version>-osx-x64.zip`
- **Windows:** `ContextDesktop-win-Setup.exe`, or `ContextDesktop-win-Portable.zip` to run it without installing

Not sure which Mac you have? Open the Apple menu and choose About This Mac. It names the chip.

### 2. Check the file before you open it

On the release page, find the value starting with `sha256:` next to your file. Then work out the same value for the
file you downloaded. In the command, replace `<file>` with your file: type the command up to there, leave a space and
drag the file into the window.

- **Mac**, in the Terminal app: `shasum -a 256 <file>`. Check the `.zip`: if Safari has unzipped it
  and moved it to the Trash, drag it back to Downloads first.
- **Windows**, in PowerShell: `Get-FileHash <file>`

The two values must be the same; capital or small letters don't matter (`Get-FileHash` prints capitals). If they
differ, delete the file and any `Context.app` unzipped from it, and open neither. A match shows that you have the file
GitHub holds, not who built it.

### 3. Open it the first time

Do this only for a file you downloaded from the release link above. You only need these steps once.

**Mac**

1. Unzip the file, if Safari hasn't done it already.
2. Open `Context.app`. macOS blocks it. Close the message without choosing `Move to Trash` (on recent macOS, click
   `Done`).
3. Open System Settings > Privacy & Security and click `Open Anyway`.

The other way: open Terminal, go to the folder that holds `Context.app` (for your Downloads folder, type
`cd ~/Downloads`) and run this once:

```sh
xattr -dr com.apple.quarantine Context.app
```

Then open `Context.app`. Keep it in your Applications folder: only a copy there updates itself.

**Windows**

1. Run `ContextDesktop-win-Setup.exe`.
2. On the SmartScreen warning, click `More info`, then `Run anyway`.

If you took the Portable file, unzip it and open `Context.exe`. If the same warning appears, use the same two clicks.

## Command line

`context help` lists every command. Results go to stdout, errors to stderr as one line. Exit codes: 0 success,
1 error, 2 usage error.

### Subpages

A note can have subpages: the children of `Meetings.md` are the `.md` files in the `Meetings/` folder next to it, to
any depth. A subpage's name is its path with `/` on every OS, so `notes` lists `Meetings/Meeting 1` right after
`Meetings`, and `note show` and `export` take that name (quote it when it has spaces):

```sh
context note show "Meetings/Meeting 1"
```

The name is only matched against the note list, never used as a file path. `import` and `capture` write top-level
notes only; subpages are created, moved and deleted in the desktop app.

### People

Write `@[Anna Schmidt]` in a note to mention a person (at the start of a line or after a space; not in code).
The desktop app's people list shows everyone mentioned, with the number of notes that mention them, and a person's
page lists those notes, then the appointments whose title or location mentions the person or that list them as an
attendee, latest first, then the open todos that mention them and the done ones (latest done first). Appointments
come from `calendar/*.ics` and the last downloaded copy of the Exchange calendar. In the desktop app, clicking a
mention (in a note or in the todo list) opens the person's page `people/Anna Schmidt`, creating it (and `people`)
on that click if needed. A done todo stays in `todos.json` with a `done` field; 30 days after it was done it
moves to `todos-archive.json` next to it, and the person's page (and `context item`) still lists it.

Give a person shorthands with an `aliases::` line on their page, for example `aliases:: Anna, AS` on
`people/Anna Schmidt`: then `@[Anna]` and `@[AS]` in any note count as mentions of Anna Schmidt in the desktop
app's people list and on her page. A person's full name always wins over an alias. An alias that two people share
links to no one: clicking such a mention in the desktop app shows a hint instead of making a page, and both person
pages warn about it. Alias changes count from the next run.

### Attributes and page types

Give any page attributes with plain lines that start with a key, then `::`, then the value:

```markdown
# Anna Schmidt

affiliation:: [[ACME]]
role:: Bereichsleiter
```

A key starts with a letter (then letters, digits, `-`, `_`; at most 50) and is matched ignoring case; the line must
start at the beginning (no indent, not in code). A line with no value, such as `role::`, is a placeholder and finds
nothing. A value that is one `[[link]]` is also a note link, so `ACME` lists Anna under `linked from`.
`context find role Bereichsleiter` prints the names of the notes with that attribute, one per line (none: no output);
values match ignoring case, and `[[ACME]]`, `ACME` and `acme` are the same value.
An `affiliation::` value is a comma-separated list, so `affiliation:: [[ACME]], Beta GmbH` gives Anna two affiliations,
and `context find affiliation Beta GmbH`, `/find` and the People filter match her on either one. A comma always splits
it, so write a name that contains a comma as a link (`[[Smith, Jones & Co]]`); other keys are never split.

A page's types are its `type::` lines (`type:: organization`); a page under `people` without one is a `person`.
`context find type person` lists them. Each type has attributes (`person` comes with
`aliases`, `affiliation` and `role`, `organization` with none). Define your own type as a subpage of a top-level note `types`,
for example `types/project` with the lines `attribute:: owner` and `attribute:: due`; a `types/person` page replaces
the built-in one. A new person page made by clicking a mention starts with one empty line per `person` attribute.
In the desktop app, `/find role Bereichsleiter` in the command palette (Ctrl/Cmd+K) lists the same notes.

### Full-text search

`context search budget 2027` prints every note whose text contains `budget 2027` (ignoring case, anywhere in a word),
one line per note: its name, the number of the first line that contains the text and that line, separated by tabs
(none: no output). The words are joined with one space and matched as one run of text, not as separate words; the
text needs at least 3 and at most 200 characters. Sensitive notes are never searched. In the desktop app,
`/search budget 2027` in the command palette lists the same notes; click one to open it.

`context search '#1234'` lists the notes that mention work item 1234 (not `#12345`), with the first line that does;
`#7` and `AB#1234` work too. `--from 2026-10-01` and `--to 2026-10-31` (both inclusive, each at most once) keep
only the notes last changed in that range. The desktop Search page has the same From and To date boxes.

### Decision log

Start a paragraph with `!d` to mark it as a decision:

```
!d We ship in March.
The beta showed no blockers, and @[Anna] agreed.
```

The paragraph runs to the next blank line, heading, code fence or list item, and the marker also works as a list item
(`- !d ...`), as the first line of a note, or after a blank line, a heading or a fence; a `!d` in the middle of a
paragraph or inside code is no decision. When the desktop app saves the note, every new marker gets a number that is
unique across all notes and is written into the text (`!d ab12-1234`, with four characters of its own for each data
folder). Notes the app writes itself (capture, note today, triage, import, the day's end, the briefing and the link
updates of a rename) and `context capture`, `dayend`, `new` and `import` are numbered the same way; sensitive notes are
never numbered. A number is never given twice, and numbers you type yourself are stepped over. If no numbers are left
(above 999999999), the app says so in red and new markers stay unnumbered. Any note can point at a decision with
`#!d1234`: the editor shows it as a link with the decision's headline as its tooltip, and a click jumps to the decision.
A copy of a decision with the same text keeps its number; with another text it gets a new one at the next save. Renaming
or moving a note in the app keeps its numbers.

Start the paragraph with `?d` instead to note an open question. List the options right below it as a bulleted list, with
their pros and cons one level deeper:

```
?d Which database do we use?

- Postgres
  - + we know it
  - - needs a server
- SQLite
```

Open questions stand above the decisions on the desktop app's Decisions page. Click a question's number or text there to
decide it on a page of its own: choose an option (`Add option` writes a new one into the note), type a reason if you
like and click `Decide`, or click `No longer needed`. The note then says `!d` with the question, the answer and the
reason, and the options stay below. You can also change `?d` to `!d` by hand. Either way it keeps its number, so links to
it still work. Decisions can't be reopened: a decided `?d` turns back into `!d` at the next save, so ask a new question
instead. `context decisions` lists decisions only.

`context decisions` prints every decision of every note, newest first, one line each: the date, the number (empty
while unnumbered), the note, the people mentioned in the paragraph (`@[Anna]`, resolved through aliases) and the
headline (the first line), separated by tabs (none: no output). `--full` prints the whole paragraph instead.
`context decisions 1234` (or `#!d1234`) prints one decision with its note, date, people and full text. The date is the
note title's leading date (`2026-11-10 Weekly sync`), else the day the note was last changed. `context decisions work`
(or `#work`, `[project alpha]`) lists only the decisions of notes with that tag. Sensitive notes are never listed, and a
text is cut at 1000 characters. In the desktop app, `/decisions` or `/decisions #work` in the command palette lists the
same decisions with their number, note, headline and a button that shows the full text; click the number or headline
to jump to the decision (an open question opens its own page). The old `Decision:` lines are no longer read.

### Similar notes

In the desktop app, `/similar` in the command palette lists pairs of notes that look like duplicates: nearly the same
title (one typo in a short title, two in a longer one; titles that differ only in numbers, like `Notes 1` and `Notes 2`,
don't count) or at least half the same text. Click a note to open it. `Keep <name>` merges the other note into the
kept one after you confirm: its text is added at the end of the kept note, links to it in other notes point to the kept
note, and the merged note is removed. Sensitive notes, notes with subpages and notes whose attachments are in another
folder can't be merged. Nothing is lost: the merged note's last text stays in its history. To get it back, create a
note with its old name and open History from the More actions menu.

### Daily note

`context today` prints today's note, named after the date (for example `2026-10-29`). When it doesn't exist yet it
is created first with the day's appointments and the todos due today or earlier; an existing note is printed as it
is and never changed. In the desktop app, `/today` in the command palette opens the same note.

### Meeting notes

`context current` numbers today's appointments (`1`, `2`, ...). `context meeting 2` prints the note for appointment 2,
named after its date and title (for example `2026-10-29 Review Q4 plan`). When it doesn't exist yet it is created first,
tagged `#meeting`, with the appointment's title, time, location and attendees; an existing note is printed as it is and
never changed. A new note also gets the still-open points of the same meeting's previous note (its open
`- GLATER` todos and `- LATER` checkboxes, and the lines under an `Open points` heading) under `## From last time`, with a link to that note; the
previous note is only read, never changed. A new note has empty `## Notes`, `## Decisions` and `## Actions` sections;
a todo you write under Actions (`- GLATER Send minutes`) shows up in `context todos` like any other note todo. In the
desktop app, `/meeting 2` in the command palette opens the same note (numbered as `context current` numbers them).

You don't need the number: `context meeting` alone picks the appointment that is running now, or else the next one
today; `context meeting 14:00` picks the one running at 14:00, and `context meeting review` the one whose title is
`review` (ignoring case) or else contains it. `/meeting`, `/meeting 14:00` and `/meeting review` do the same in the
desktop app.

To carry one point over without moving it under `Open points`, mark its checkbox `- [>]`: right-click the box in the
editor, or press Ctrl+Alt+N (Cmd+Option+N on a Mac) with the caret in the line, and do the same again to take the mark
off. The box shows an arrow, and the next note lists the point as an open `- LATER` checkbox. A `- [>]` line stays in its
note like any checkbox: no todo view lists it.

### Day's end

`context dayend` moves the todos due today or earlier to tomorrow, listing them in both daily notes (`## Moved to
tomorrow` and `## Moved from <date>`). `context dayend 2026-11-14` closes that day instead. A `## Worked` section an
older version wrote stays as it is. In the desktop app, `End the day` is the first item of the More actions menu (the
three dots) while today's note is open; nothing closes the day by itself.

### Standup

`context standup` prints a standup to paste into a chat, in three blocks: `Yesterday (<date>)` with the todos done on
the last workday (the latest Monday to Friday before today) as `- Done:` lines, or `- Nothing logged.`, `Today` with today's
appointments and due todos, and `Blocked` with every open waiting-for todo and its follow-up date. It only reads.
In the desktop app, `Standup` (right after `End the day` in the More actions menu of today's note) and `/standup`
write the same text into today's daily note as a `## Standup` section, replacing an earlier one.

### Quick switcher

In the desktop app, Ctrl+P (Cmd+P on macOS) opens a box that finds notes by part of their name: the letters you type
must appear in that order, ignoring case (`mtg` finds `Meeting notes`). Recently opened notes come first, then pinned
notes, then the rest. Up and Down pick a note, Enter opens it, Esc closes the box. A name that matches no note offers
`Create "<name>"`, which creates the note and opens it.

The same box opens from `Split view` in the top bar. There it also offers pages, such as Todos, Search or Settings,
each marked `page`; the one you pick opens to the right of your note. After a restart Context brings back both sides with
their notes and pages, or the page that was open alone. Pages come back fresh, without your search text or filters.

### Saving

The desktop app saves the open note by itself one second after you stop typing; the line under the note says
`Saving…` and then `Saved.` in grey. Ctrl+S (Cmd+S on macOS) and `/save` save at once. Opening
another note, the person behind a mention, `/today`, `/briefing` or `/meeting`, and closing the window save first, so
`Discard changes to <name>?` only appears when that save failed; its red reason stays under the note, and your text
stays in the editor. Rename, New subpage, Move, Mark sensitive, Make plain, Restore this version, Export, Share, a capture
into the open inbox and triage into the open note also save first, and say `Save <name> first.` only when that save
failed. A note that changed on disk since you opened it is never overwritten: the save is refused in red.

### Note history

The desktop app keeps the previous text of a note as a version every time you save a change in it; while it saves by
itself, it keeps at most one version every five minutes. The versions sit
in a `.history` folder next to the note (`.history/<title>/`), at most 50 per note and 25 MB in total; the oldest go
first. `History` in a note's toolbar lists them, shows how each differs from the saved text (removed words are
crossed out, added words underlined; very long or very different lines are only marked as a whole), and
`Restore this version` puts one back after asking (the current text is kept as a version too). To keep a version for
good, choose it in History, give it a name if you like, and click `Protect this version`: it no longer counts and is never removed by
itself. A note can have 50 protected versions; `Remove protection` makes one an ordinary version again. Renaming or
moving a note takes its history along; deleting the note removes it, protected versions included. Captures, the day's
end, the briefing, imports and the command line keep no versions. A sensitive note's versions stay sealed and can be
protected, but not named: marking a note sensitive drops the names. Making it plain removes all of them. A Context from
before protected versions doesn't show or move them, and doesn't remove them either.

Context can also thin out old versions by age: all versions of the last 7 days stay, one per day for 3 months and one per
week before that. If a note still has more than 50 versions or 25 MB, its last 7 days go down to one per day first, then
the oldest daily versions to one per week, and only then do the oldest go. Protected versions and the newest one always
stay. Nothing is thinned out by age until you agree: when there are versions to remove, a line at start says how many,
`Show preview` lists them per note, and `Thin out` removes them, which can't be undone. From then on each note is thinned
out whenever it gets a new version. After `Not now` the question doesn't come back; `Thin out by age…` in a note's
History opens the same preview for all notes. The answer counts for this data folder only.

Renaming a note in the desktop app also updates every `[[link]]` to it, and to its subpages, in your other plain notes:
the `#heading` and `|alias` parts stay, and links in code are left alone. When links change, it first asks `Rename
<old> to <new>? Links in <n> notes will be updated.`; each changed note keeps its previous text as a version, so any
link update can be undone from History. A new name that links can't be written with (one with `#`, `|`, `[`, `]` or a
backtick) is refused before anything changes. When some notes can't be updated, the line in red names them. Links
inside sensitive notes are not updated.

- After a sensitive note is renamed, its old title stays readable in the file names of its older versions
  (`.history/<new>/<id>~<old>.ctxs`) until they are pruned or the note is deleted, just as a sensitive note's own file
  name is readable.
- A version's path holds the note's title twice (file names of about 130 characters), so on Windows a long data
  folder path can hit the path length limit; the save then fails with `Can't keep the old version of <name>. Nothing
  was saved.`
- When `.history` in a folder is broken (for example a file or a link called `.history`), every save of the notes in
  that folder fails with the same message. Remove that `.history` entry from the data folder to fix it.

### Attachments

Drop images (PNG, JPEG, GIF, WebP) or PDF files onto an open note in the desktop app to attach them, at most 10
files of up to 10 MB each per drop. The app checks each file's type from its bytes, never from its name, and stores it
in the `.attachments` folder of the note's level (next to the note file), under a cleaned name (`My Shot (1).PNG`
becomes `My-Shot-1.png`; a name already taken gets `-2`, `-3` and so on). It inserts a link at the drop position:
`![shot.png](.attachments/shot.png)` for an image, which shows in the note, and `[plan.pdf](.attachments/plan.pdf)`
for a PDF, which opens in the system's PDF viewer when you click it. The inserted links are an edit like any other: the
note saves itself a second later. Sensitive notes can't have attachments.
You can also paste a picture (a screenshot, a copied image) with Ctrl+V / Cmd+V: it is stored the same way as
`paste-yyyyMMdd-HHmmss.png` (`.jpg`, `.gif`, `.webp`) and shows at the cursor; a clipboard that also holds text pastes
the text (manual check: Cmd+Ctrl+Shift+4, then Cmd+V on macOS; Win+Shift+S, then Ctrl+V on Windows).

Moving a note to another level takes the attachments it links along into the new level's `.attachments` folder
(renamed with `-2` and its links updated when the name is taken there). An attachment that another note in the old
level still links is copied, so both notes keep working. If anything goes wrong, nothing is moved. Deleting a note
removes the attachments that only it links in its level; ones another note links stay.

- A note that links more than 100 different attachments isn't moved to another level (`Can't move the attachments
  of <name>. Nothing was moved.`), and deleting it removes none of its attachments.
- An older kept version of a moved note still holds the old attachment names, so restoring it can link a missing or
  different file.

### Diagrams

In the desktop app, a fenced block whose first word is `mermaid` (```` ```mermaid ```` or `~~~mermaid`) is drawn as a
Mermaid diagram in the page editor. Click the diagram, or move the cursor into the block, to
see and edit its text above it; the diagram is drawn again as you type. While it is drawn the block says
`Drawing diagram…`, and a diagram that can't be drawn keeps its text with `Can't draw this diagram.` in grey. Mermaid
ships with the app and runs in a sealed-off frame with no network; the note file keeps the plain text and is never
changed by drawing. Share, export and the command line show the block as code. Known limit: if the diagram frame never
loads or hangs, the block stays at `Drawing diagram…` (there is no timeout).

### Sharing a note

To send a note to someone who doesn't use Context, choose `Share` in the desktop app's More actions menu (or `/share`
in the command palette) and then `Choose file…`. The note is saved as one web page (`<name>.html`) that opens in any
browser: headings, lists, task items, quotes, code and links to web pages and e-mail addresses are kept, tags,
`[[links]]` and `@[mentions]` become plain text, and the note's attached images are inside the file, so it needs
nothing else and loads nothing from the internet. Lines tagged `#private` are left out unless you clear the box. A
sensitive note can't be shared, just as it can't be exported: it is never written out as plain text. The page is written outside the Context folder only, and an existing file is never overwritten.

### Backup

In the desktop app, Settings has *Backup*: `Back up now` saves the open graph as one ZIP,
`Context-<graph>-<date>-<time>.zip`, in a folder you choose outside the Context folder. Context remembers the folder
(`Change folder` picks another one) and shows when the last backup was made; it never overwrites or deletes an older
backup. The ZIP holds your notes with their history and attachments, todos, themes, templates and settings. It is not
encrypted, so keep it somewhere safe. Sensitive notes stay sealed in it: to open them on another computer you need your
recovery file (`.pfx`) and its password. The calendar link is not in the backup; paste it again after a restore.

`Restore from backup` in the same section gets the notes back: choose the ZIP, then a new, empty folder. Context checks
the ZIP, names every file it can't restore and asks for a name, then unpacks the files and adds the folder as a new
graph. The open graph stays as it is; you switch to the restored one under *Graphs*.

### Todos inside notes

Todos use Logseq's keywords. Write an action item as a todo line anywhere in a note:
`- GLATER call Anna due:2026-11-20` (the `G` makes it global; `*` or `+` instead of `-` and indenting work too; the
`due:yyyy-MM-dd` word is optional and can stand anywhere in the line). `- GNOW text` is a todo you are working on, and
`- GDONE text` a done one. A `- LATER text` line (`- NOW`, `- DONE`) is a plain checkbox that stays in its note: no
todo view lists it. In the editor a todo's line has a blue tint and a small dot after its box, a checkbox's line a grey
one, and a NOW item a half-filled box; typing `- GLATER ` or `- LATER ` (or another keyword, or the old `- { } ` /
`- [ ] `) at the start of a line makes that kind of item at once. Ticking writes `DONE`/`GDONE`, unticking
`LATER`/`GLATER`, and Ctrl+Enter (Cmd+Enter on a Mac) cycles LATER, NOW, DONE. Enter after a todo or checkbox starts a
plain line; Alt+Enter (Option+Enter on a Mac) starts the next open one of the same kind instead. A `- [>]` checkbox
is carried to the next meeting (see Meeting notes): right-click an open checkbox's box or press Ctrl+Alt+N
(Cmd+Option+N on a Mac) to mark it, or type `- [>] `; ticking it makes it `- DONE`. An imported file's todo lines (`TODO`, `[ ]`, `DOING` and
the others) all become global todos.
The todo sidebar and `context todos` list it with the todos from `todos.json`, sorted by its due date (on the same
date the `todos.json` todos first; todos without a date last), with the note's name; in the app the name opens the
note. `context todos` prints such a todo as `2026-11-20\tcall Anna\tMeeting` (`-` as the date when it has none).
Ticking it in the sidebar or `context todo done call Anna` writes `- GDONE` into that
line of the note, and only when the line is still exactly as it was listed; otherwise nothing is written and you see
`The todo's line in <note> changed. Open the note and tick it there.` Ticking it in the note itself removes it
from the list. Lines in code blocks, sensitive notes and numbered lists (`1. GLATER`) are not listed.
After a tick in a todo list of the app (or `/done`), the status line offers `Undo` for 10 seconds; it or `/undo`
reopens the todo.

Before this version note todos were written `- [ ] text`. The first start of the app rewrites every such line once
(`- [ ]` to `- { }`, `- [x]` to `- {x}`; only those three characters change, and the old note stays in its history)
and reports `Changed <n> todo line(s) in <m> note(s) to
- { }.`. A note it can't convert keeps its text and is named: `Can't convert the todos in <note>.` The file
`.migrations/todo-braces` in the Context folder records the run, so a `- [ ]` written later stays a checkbox.
Right after it, the same start moves every box to Logseq's keywords once (`[ ]` to `LATER`, `[x]` to `DONE`,
`{ }` to `GLATER`, `{x}` to `GDONE`; `[>]` stays) and reports `Changed <n> todo line(s) in <m> note(s) to
Logseq notation. Originals in .migrations/todo-logseq-backup/; delete that folder once you're happy with the
result.`; `.migrations/todo-logseq` records that run. Before it changes a note, it copies the note as it was into
`.migrations/todo-logseq-backup/` in the Context folder, under the same path (only the notes it changes). If a copy
fails, it changes nothing, says so, and tries again on the next start. To undo the move, quit Context and copy the
files in that folder back over your notes (for example
`cp -R .migrations/todo-logseq-backup/. .` inside the Context folder); delete the folder once you no longer need it.
The command-line tool never makes these changes: until the app has run once, its todo commands don't see the old
lines and say on stderr `Some notes still have old todo boxes, which todo commands don't see. Open the Context app
once to change them to Logseq notation.`

### Timed reminders

Give a todo a time to be reminded at: `context todo add 2026-11-16 14:00 Call Anna` (the time is `HH:mm`, or `H:mm`,
from `00:00` to `23:59`, right after the date). `context todos` then prints `2026-11-16 14:00` before the text, and
within one date the todos without a time come first, then the timed ones by time. In the desktop app the todo entry
row has a time field next to the date, and `/todo 2026-11-16 14:00 Call Anna` in the command palette does the same.
While the desktop app runs it checks every 30 seconds and shows a system notification (title `Context`, body
`14:00 Call Anna`) once for each open todo whose time has come; more than 3 at once are one `<n> todos are due.`
notification. A todo whose time passed while the app was closed is shown at the next start. The command line never
notifies. Each todo reminds once (`todos.json` notes that with a `notified` field); moving it with the day's end or
the next todo of a recurring one reminds again. On macOS the notification comes through `osascript`, on Windows
through PowerShell, so it may show `Windows PowerShell` as its source.

### Weekly review

`context review` prints one page for a weekly review: `Review, <from> to <to>` (the last 7 days, today included), then
`Changed notes` (when each note was last written, newest first; sensitive notes are left out), `Done todos` (the
lines of the done log dated in those 7 days, or `No todos done.`), `Overdue` (open todos due before today) and
`Next week` (the appointments from tomorrow to 7 days ahead, one line per day an appointment touches). Every heading
is printed, also when its section is empty; only `Done todos` is left out when `done.md` can't be read. It never
opens `context.db`. In the desktop app, `/review` in the command palette shows the same page; click a note to open it.

Each todo you mark done (in the app or with `context todo done`) is added to the note `done.md` as
`- yyyy-MM-dd <text>`, plus ` (due yyyy-MM-dd)` when it had a due date. It is an ordinary note you can edit. In the
desktop app, `/donelog` shows it grouped by week, newest week first.

### Work items

A work item is referenced as `#1234` (digits only, so it is never a tag), or as `AB#1234` as Azure Boards
writes it. Its page is the note `items/1234`:
above its links it shows the notes, todos, people and meetings that mention `#1234` and the commits whose message
mentions it in
the git repositories you list in Settings, under *Repository folders* (absolute paths, at most 20; stored as
`"repositories"` in `settings.json`). `git` must be on the app's PATH.

`context item 1234` prints the same sections as text (`Item #1234`, `Notes`, `Todos`, `People`, `Meetings`,
`Commits`), `context item 1234 --json` as one JSON object, and `context item 1234 --open` creates the page when it is
missing and opens it in the desktop app (starting it when it isn't running; macOS and the installed Windows build).

```powershell
(context item 1234 --json | ConvertFrom-Json).commits.Count
```

### Outlook

On Windows with classic Outlook, the desktop app can show the day's Outlook appointments next to the ones from
`calendar/*.ics` and the Exchange calendar. Turn it on in Settings, under *Outlook*: `Read calendar from Outlook`. It
is off by default and stored as `"outlook":{"enabled":true}` in `settings.json`. Context reads the Outlook that is
already running, with the profile you are signed in with: no app registration, no token, and it never starts Outlook,
never changes anything in it and stores nothing from it on disk, except today's appointments in the morning briefing
(`briefings/<day>.md`). For appointments it reads only the default Calendar (title, location, start, end, all day),
at most every five minutes. Outlook may ask whether Context may access it. The morning briefing saves today's
appointments in a file in the briefings folder. If you deny Outlook access, the appointments panel shows `Can't read
Outlook (access denied).`. With Outlook closed it shows `Outlook isn't running.
Start it to see its appointments.`. The new Outlook and other systems can't be read; the section says so, and a
calendar link works instead. The command-line tool doesn't read Outlook.

### Mail digest

On Windows with classic Outlook, the desktop app can suggest todos and notes from your recent mail. It is off by
default: turn on `Read calendar from Outlook` and then `Suggest todos from Outlook mail` in Settings, under *Outlook*
(stored as `"mailDigest":{"enabled":true}` in `settings.json`). Open the page with `/digest` in the command palette.
Context reads your mail only when you click `Read mail`: the Inbox of the last seven days, at most 200 mails, and of
each only the subject, the sender's name, when it arrived, its kind and the first 4000 characters of its text. Private
and confidential mails are skipped. Fixed rules on this computer (no AI model) make the suggestions:

- a sentence that starts with *please*, *can you*, *could you*, *bitte*, *kannst du* or *könntest du* becomes a todo
  due today (at most three per mail);
- a mail with a line ending in `?` becomes the follow-up `Reply to <sender>: <subject>`, due in two days;
- a meeting request becomes a new note named after its subject, with the sender and the date.

Each suggestion has `Accept` and `Dismiss`. Nothing is added to your todos or notes until you accept it; a dismissed
suggestion stays hidden until Context restarts. Context never changes, sends or moves a mail, stores no mail on disk,
and the command-line tool, `review` and the briefing never see it.

### Web links

Write or paste a web or mail link as `[Name](https://example.com)` and the editor shows it as the coloured, underlined
word `Name` once you type the closing `)`; text after it, such as `: more`, stays plain. The file keeps the link exactly
as you wrote it, and renaming the link's text keeps its address as written. Hover a link to see its address;
Cmd+click (Ctrl+click on Windows) opens it in your default browser or mail app, and a plain click only places the cursor
so you can edit it. Only `http://`, `https://` and `mailto:` links open; any other link, or one with a user name in it
(`https://a@b.com`), shows the red line `Can't open this link.` Attachment PDFs still open on a plain click.

### Smart paste

When you paste plain text into a note in the desktop app, Context tidies it up:

- Cells copied from Excel or Teams (tab-separated, 2 to 500 rows, the same number of columns on every row, no `|` in
  a cell) become a Markdown table in its own paragraph, the first row as the header:
  `| a | b |`, `| --- | --- |`, `| 1 | 2 |`. Context shows the table as text; it is not drawn as a grid.
- A lone web link (`http://` or `https://`) goes in as you pasted it. If you turn on *Fetch page titles for pasted
  links* in Settings, under *Pasting*, Context then downloads that page (one request, no cookies, no saved
  passwords, at most 256 KiB, 3 seconds) and replaces the link with `[page title](link)`, but only if you haven't
  changed the link in the meantime. One undo brings the plain link back. The setting is off by default and stored as
  `"paste":{"fetchTitles":true}` in `settings.json`; while it is off, and always in sensitive notes, nothing is
  downloaded. A title that would not save as the same link (for example one holding `#tag` or `[[...]]`) is not
  used.
- A Markdown link such as `[Name](https://example.com)` in the pasted text becomes a link on `Name`; the text around
  it stays plain.
- Headings and code are left alone: pasting there works as before.

Ctrl+Shift+V (Cmd+Shift+V on macOS) pastes the text exactly as it is, with no table and no title. On macOS the app
runs in WKWebView: when it delivers the paste to the page with Shift held, Context sees that and pastes the plain
text; if WKWebView pastes natively without telling the page, you also get the plain text and no smart handling.
This has not yet been checked by hand on macOS.

A `|` you type is now saved as `|` (it used to be saved as `\|`), so tables already in your notes survive editing.
A `\|` written in a file outside Context is saved as `|` once you edit the note in the app.

### Theme

In the desktop app, Settings starts with *Appearance*: `System`, `Light` or `Dark`. `System` (the default) follows
your OS colour scheme; `Light` and `Dark` keep that look whatever the OS uses. The choice is stored as
`"appearance":{"theme":"system"}` (or `"light"`, `"dark"`) in `settings.json` and applies at once and at every start;
a missing or unknown value means `System`. The editor and every popover follow it, and Mermaid diagrams take it the
next time they are drawn (diagrams already on screen keep their colours until then). The command bar window keeps
following the OS, and the app may briefly show the OS colours while it starts.

### Note templates

Keep notes you write again and again (meetings, reviews) as plain Markdown files in the `templates` folder of the
data folder, for example `templates/meeting.md`. `context new Weekly sync --template meeting` creates the note
`Weekly sync` from it: every `{{date}}` becomes the date (`yyyy-MM-dd`), every `{{time}}` the time (`HH:mm`) and every
`{{title}}` the note's title; anything else stays as written, and no `# title` line is added. `context new <title>`
without `--template` creates a note with just its title. A template name is only matched against the files in
`templates/` (ignoring case), never used as a path; a name that isn't there prints the templates you have. In the
desktop app, `/new Weekly sync --template meeting` in the command palette does the same and opens the note.

### Command bar

On macOS, Control+Option+Space opens a small command bar in front of any app, even when Context is in the
background. Type a line and press Enter:

- `todo <yyyy-MM-dd|today|tomorrow> [HH:mm] <text>` or `todo every <weekday|day|month> <text>` adds a todo.
- `note <text>` adds `- HH:mm <text>` to the end of today's note (created first when needed).
- `capture <text>` adds the text to the inbox.
- Any other line runs nothing and shows `Type todo, note or capture.`.

Tab completes the picked suggestion (↑/↓ pick), Esc or clicking elsewhere closes the bar. A result stays in red until
you type again; a success closes the bar after a moment. On Windows and Linux there is no command bar.

Manual check (the real hotkey and window can't run in tests): with the app running, press Control+Option+Space in
another app; the bar opens centred and focused. Press it again: the same bar keeps focus. Control+Option+Shift+S
still opens only the screen-area picker, and Control+Option+Space only the bar. `todo today x`, `note x` and
`capture x` show up in Context; `status` shows `Type todo, note or capture.`.

### JSON output

Add `--json` to a read command (`version`, `todos`, `notes`, `note show`, `tags`,
`find`, `search`, `current`, `review`) to get one
JSON object on one line instead of text. Property names are fixed camelCase; missing values are `null`; dates are
`yyyy-MM-dd` and times ISO 8601 with offset. Errors stay one text line on stderr with the same exit codes, and
write commands and `help` refuse the flag.
Non-ASCII text and characters such as `+`, `&`, `'` and `<` are written as `\uXXXX` escapes, so the output is
plain ASCII; any JSON parser, `ConvertFrom-Json` included, reads them back.

| Command | Shape |
|---------|-------|
| `version` | `{"version":"1.2.3"}` |
| `todos` | `{"todos":[{"due":"2026-11-14","time":"14:00","text":"...","note":null}]}` (`time` is `null` for a todo without one; `note` is the note's name for a todo inside a note, whose `time` is `null` and whose `due` is `null` when it has no date) |
| `notes` | `{"notes":[{"name":"A","locked":false}]}` |
| `note show <name>` | `{"name":"A","text":"..."}` |
| `tags` | `{"tags":[{"tag":"work","count":2}]}` |
| `tags <tag>` | `{"tag":"work","notes":["A"]}` |
| `find <key> <value>` | `{"key":"role","value":"Bereichsleiter","notes":["people/Anna Schmidt"]}` |
| `search <text>` | `{"query":"budget","results":[{"note":"A","line":3,"text":"Budget 2027"}]}` |
| `current` | `{"today":"...","appointments":[{"start":"...","end":"...","allDay":false,"title":"ACME kickoff","location":null,"related":[{"name":"projects/ACME Rollout","tags":["acme"],"words":["acme"]}]}],"calendar":{...},"due":[...],"linkedNotes":[...]}` |
| `review` | `{"from":"...","to":"...","changedNotes":[{"name":"A","modified":"..."}],"doneTodos":[{"due":"...","done":"...","text":"..."}],"overdue":[{"due":"...","text":"..."}],"appointments":[...],"calendar":{...}}` |

PowerShell examples:

```powershell
# Todos due this week (due is ISO yyyy-MM-dd, which the [datetime] cast reads the same in every culture)
$todos = (context todos --json | ConvertFrom-Json).todos
$todos | Where-Object { [datetime]$_.due -le (Get-Date).AddDays(7) } | ForEach-Object { "$($_.due) $($_.text)" }

# Notes you can read here (not sensitive)
(context notes --json | ConvertFrom-Json).notes | Where-Object { -not $_.locked } | Select-Object -ExpandProperty name

# Today's appointments as start and title
$current = context current --json | ConvertFrom-Json
$current.appointments | ForEach-Object { "$($_.start) $($_.title)" }
if ($null -eq $current.due) { Write-Warning 'todos.json could not be read' }

# Meeting prep: the notes related to each of today's appointments
$current.appointments | ForEach-Object { "$($_.title): $(($_.related | ForEach-Object { $_.name }) -join ', ')" }

# Notes changed this week
(context review --json | ConvertFrom-Json).changedNotes | ForEach-Object { "$($_.modified) $($_.name)" }

# The text of one note
(context note show Plan --json | ConvertFrom-Json).text

# Everyone at ACME
(context find affiliation ACME --json | ConvertFrom-Json).notes
```

`current` writes its document even when part of the data can't be read: then it exits 1, its error lines are on
stderr, and `due` or `linkedNotes` is `null` (and each appointment's `related` when `context.db` can't be read).
`review` does the same: `overdue` is `null` when `todos.json` can't be read, and `doneTodos` (the entries of the done log `done.md`, `due` `null` without a due date) is `null` when `done.md` can't be read.

`related` lists up to three notes per appointment that share a tag or a title word with the appointment's title or
attendee names (meeting prep): `tags` are the matching tags (raw, without `#`), `words` the shared title words. Only
`current` has it; the appointments of `person` don't. In text mode `context current` prints each as
`related<TAB><name><TAB><matches>` right after its appointment line.

### Use with Claude Code

`context mcp` serves your notes, todos and today's calendar to an MCP client such as Claude Code, read only, over
the standard input and output. Add it once:

```sh
claude mcp add context -- context mcp
```

Use `context --graph work mcp` to serve another graph. The tools are `search_notes`, `read_note`, `list_todos`,
`today_calendar` and `work_item` (details in [docs/mcp.md](docs/mcp.md)). Nothing is ever written. Notes or lines
tagged `#private` are never returned, and sensitive notes are never read. Note text reaches the AI as data it may
act on, so connect the server only to clients you trust.

## Building Context

You need the .NET 10 SDK. The screen where you decide a question is the package `Verdict.DecisionUi` from GitHub Packages,
which asks for a token even to read. Create a personal access token (classic) with only the `read:packages` scope and put
it in your environment, never in a file of this repository:

```sh
export NuGetPackageSourceCredentials_github="Username=<your GitHub name>;Password=<token>"
dotnet build
dotnet test
```

Every other package comes from nuget.org. In GitHub Actions the checks use the workflow's own token, for which the
Context repository needs read access in the package's settings (`Manage Actions access`). Releases use the repository
secret `VERDICT_PACKAGES_READ_TOKEN` (`docs/release.md`, Package source).
