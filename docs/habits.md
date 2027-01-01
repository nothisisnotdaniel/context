# Habits

Job 1182. A graph keeps a short list of habits, and a daily note shows one checkbox per habit where its text has a
`{{habits}}` line. A tick is kept in `habits.json`, never in the note: ticking changes neither the note file nor the
editor's text, dirty state or undo history.

## The file (Core)

`src/Context.Core/HabitStore.cs`, `HabitStore(root)` over `<root>/habits.json`:

```json
{"habits":[{"id":"h1","name":"Walk","removed":false}],"ticks":{"2026-12-30":["h1"]}}
```

- `Read()` gives a `HabitFile`: every habit in the order added (`Active` leaves out the removed ones) and the ticks by
  day. A missing file is empty. The file is read through `BoundedFile` at `MaxBytes` (1 MiB) and strictly: duplicate
  properties, an unknown property, a bad id, name or date, more than `MaxHabits` habits, a tick on an unknown id or the
  same id twice in one day throw `HabitFileException` (`Can't read habits.json.`). A broken file is never read as
  empty and never overwritten.
- Ids are `h<n>`; the next one is the highest ever given plus one, so an id is never reused, not even after a remove.
- Names are trimmed and 1 to `MaxNameLength` (60) characters, with no control or `SafeText.IsInvisible` character,
  and unique ignoring case among the active habits (a removed name can be added again; it gets a new id).
- Limits: at most `MaxActive` (30) active habits and `MaxHabits` (200) in all, removed ones included.
- Writers `AddHabit(name, out id)`, `RenameHabit(id, name)`, `RemoveHabit(id)` and `SetTick(day, id, ticked)` return a
  `HabitChange`. Each reads the file first, so a read failure writes nothing, then writes a `PrivateFile.OpenNew`
  temp file and moves it over `habits.json`; a result over `MaxBytes` is refused (`TooLarge`). `RemoveHabit` only sets
  `removed` and keeps the habit's ticks; `SetTick` adds or removes that one id on that one day, and a day left empty is
  dropped. A tick on a removed or unknown habit is `Missing`.
- `DailyNote.TryParseName(name, out day)` is true only for an exact invariant `yyyy-MM-dd` that `NameFor` gives back;
  it decides which notes are daily notes for the widget.

`habits.json` goes into the backup ZIP ([backup.md](backup.md)).

## Desktop

- `DesktopActions.AddHabit`, `RenameHabit`, `RemoveHabit(id, Confirmation)` and `SetHabitTick(day, id, ticked)` run
  the writers through `Run`. Their texts are constants: `Added the habit <name>.`, `Renamed the habit to <name>.`,
  `Removed the habit <name>. Its earlier ticks stay.`, and for a refusal `A habit name is 1 to 60 characters, without
  control or invisible characters. Nothing was saved.`, `There is already a habit of that name. Nothing was saved.`,
  `A graph can have at most 30 habits. Nothing was saved.`, `A graph can keep at most 200 habits, removed ones
  included. Nothing was saved.`, `habits.json would be over 1 MB. Nothing was saved.`, `That habit is no longer there.
  Nothing was saved.`, `Can't read habits.json. Nothing was saved.` and `Can't save habits.json. Nothing was saved.`
- `DesktopState.Habits()` gives a `HabitsView` (the active habits and the ticks by day, or `Unreadable`) and never
  throws. `HabitsView.WidgetJson(day)` is what the editor gets: `{"habits":[{"id","name","ticked"}]}` for that day,
  or `{"problem":"Can't read habits.json."}`.
- **Settings**, section *Habits* after *Backup*: the active habits, each with *Rename* (a field with *Save name* and
  *Cancel*) and *Remove* (a confirm dialog `Remove the habit <name>? Its earlier ticks stay.`), a name field with
  *Add habit*, the result line (red on a refusal), `No habits yet.` while there is none, and a red `Can't read
  habits.json.` when the file is unreadable, which leaves the file as it is and shows no name field then. Names show through `DesktopText.OneLine`. Each graph
  has its own `habits.json`, so each graph has its own list.
- **The widget**: `NoteEditor` sends `EditorInterop.SetHabitsAsync` (`ContextEditor.setHabits`) only for a note whose
  name passes `TryParseName` (so a top-level daily note) and only while it is open (a sealed daily note that is locked
  or can't be unlocked gets none), after every mount and on every state change; of overlapping loads only the newest
  sends. A checkbox calls the one `[JSInvokable]` `OnHabitToggled(id, ticked)`, which drops an id that isn't `h<n>`
  and only raises `HabitToggled`; `NoteEditor` passes it with its day to `OnHabitToggled`, which `Main.razor` binds to
  `Actions.SetHabitTick`, and then draws the widget again from the file, so a refused tick shows as stored. Only a
  refusal or failure shows, as a red status line.

## Editor bundle

`editor/src/habits.js` (DOM-free) finds the first textblock whose whole trimmed text is `{{habits}}`, outside code
blocks. The `habits` plugin in `view.js`, while `setHabits` has data and the selection is outside that textblock,
hides its source with a node decoration and draws a widget before it: `div.habits`, a thin frame (`var(--line)`) that
starts with a small grey `p.habits-title` `Habits` (job 1184), then one `label.habit` per habit, one per line
(`input type=checkbox`, `data-id`, the name as `textContent`), a grey `No habits yet. Add them in Settings.`, or a red
`p.habits-problem`. The checkbox stays a real one (Space ticks it, `:focus-visible` shows a ring in
`var(--accent-strong)`), drawn with `appearance: none` as the todo box: `.task-box`'s `☐` and, ticked, `☑` at the
note text's size, on the first line of the name, which wraps beside it. Each habit row is only as wide as its box and
name (`align-self: flex-start`). It is built with `createElement` and `textContent` only, so a name never becomes
markup, and it changes no text. The widget's key holds the problem or the habits' ids and names, never the ticks: a
tick keeps the drawn widget (and the focus on its checkbox), and `setHabits` puts the ticks it gets on the drawn
boxes, so after a refused or failed change the box shows the stored state again. A mouse press on the widget's own
background or its title (not on a habit) puts the caret into the line, which shows its source again. Colours come
from the theme variables (`editor.css`). Jint test hooks: `habitsJson`, `habitsWidgetTest`.
