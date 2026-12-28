# Changelog notes

Job 1062. At the first start of a new proper release the desktop app shows what changed: it writes one ordinary note
`Changelog/Changelog X.Y.Z` per new version and opens the newest one, once, instead of today's note. There is no
setting for it, and the command line and the MCP server write none of it.

## What the app ships

- `Context.Desktop.csproj` embeds the repo's `CHANGELOG.md` as the resource `CHANGELOG.md`, once the file exists
  (`changelog.py collect` makes it, see [release.md](release.md)).
- Its assembly metadata `ReleaseVersion` holds `$(Version)`, only when that was passed (`-p:Version=X.Y.Z`, as
  `release.yml` does): the SDK sets its default `1.0.0` after the project file, so a plain build and `dotnet run` have
  no such item.
- `ShippedChangelog.Of(assembly)` reads both. Only a plain `X.Y.Z` counts as a version, so a develop build
  (`0.6.0-develop.3`) has none, writes nothing and leaves `lastSeen` alone. `Program.cs` sets it as
  `DesktopActions.Changelog`; without it (the tests' default) nothing happens.

## Which versions (Core)

`src/Context.Core/ChangelogNotes.cs`:

- `ParseVersion(text)` takes `X.Y.Z` without leading zeros (at most nine digits per number). Versions compare by
  number, so 0.10.0 is above 0.9.0.
- `Unseen(changelog, lastSeen, running)` gives the sections above `lastSeen` and at most `running`, oldest first. With
  no `lastSeen` (the first run ever, or a malformed value) only the running version counts. A section is the lines
  under `## X.Y.Z` up to the next level 1 or 2 heading, without outer blank lines; a missing or empty one is left out
  and is no error.
- `Ensure(notes, section)` works like `Briefing.Ensure`: it makes the top-level `Changelog` note when missing and the
  page `# Changelog X.Y.Z`, a blank line and the section. An existing page is never changed (`Existing`); a sensitive
  `Changelog` gets nothing (`Sensitive`).

## At start (desktop)

`DesktopActions.AutoOpenToday()` first makes sure of today's note, as on every start, and then writes the changelog
notes, also when today's note failed. Its result is always today's note's.

- `settings.json` keeps `"changelog":{"lastSeen":"X.Y.Z"}` (`SettingsStore.ReadChangelogSeen`, `MarkChangelogSeen`), so
  it holds per data folder. It is saved before any note, so a deleted note never comes back; it is never lowered, and an
  older or equal release writes nothing. When the file can't be read or written, no changelog note is written.
- A note that can't be written is skipped and the others are still written.
- The newest note written or found is offered with `DesktopState.OfferChangelogNote(name)` in place of today's note;
  with none, today's note is offered as before. `Main` opens it under the same rule as today's note: with another note
  or a page shown (a restored split view too), it doesn't open and waits in `Changelog`.
- The morning briefing is still written, but it doesn't replace the changelog note opened at this start: while that note
  is the open one, the status line reads `Today's briefing is ready: briefings/<day>. Type /briefing to open it.`

## Tests

`ChangelogNotesTests` (Core), `SettingsStoreTests` (the `changelog` section), `StartNoteActionsTests` (the start-up call
on real files, with a second start on the same folder), `MainTests` (the open note and the briefing in both orders) and
`DesktopSourceTests` (the project's marker, the embedded file and the write rules).
