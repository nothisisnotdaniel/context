# CLAUDE.md migration checklist

Read this to check that the slimmed `CLAUDE.md` kept every rule of the old one: it maps each bullet of the old file
(`git show develop:CLAUDE.md` before the slim-down, 2536 lines) to where its text now is.

The moved text keeps its wording. Text moved into `docs/` is copied as it was; the four `desktop-*.md` parts of the
desktop layout and the editor-bundle part of Stack lose only their list indentation. In the text kept in `CLAUDE.md`,
lines are rewrapped to at most 120 characters and job references are dropped (for example "(job 274)",
"(jobs 171 and 172)", "job 175:" and "since job 381"); nothing else changes. The `## Lessons` section (old lines
2532-2536) stays last in `CLAUDE.md`, byte for byte.

## Bullets

| Old lines | Bullet | Now in |
|-----------|--------|--------|
| 5-9 | top: What it is | `CLAUDE.md` (What it is) |
| 10-331 | top: Tags | `docs/tags.md` (Tags) |
| 13-33 | second: `TagParser.Parse` | `docs/tags.md` (Tags) |
| 34-60 | second: Note links | `docs/tags.md` (Tags) |
| 61-110 | second: People | `docs/tags.md` (Tags) |
| 111-164 | second: Work items | `docs/tags.md` (Tags) |
| 165-179 | second: Attributes and page types | `docs/tags.md` (Tags) |
| 180-210 | second: Full-text search | `docs/tags.md` (Tags) |
| 211-281 | second: Decision log | `docs/tags.md` (Tags) |
| 282-305 | second: Glossary | `docs/tags.md` (Tags) |
| 306-316 | second: Similar notes | `docs/tags.md` (Tags) |
| 317-331 | second: Tag board | `docs/tags.md` (Tags) |
| 332-457 | top: Views | `docs/views.md` (Views) |
| 333-342 | second: Review view (job 169) | `docs/views.md` (Views) |
| 343-364 | second: Done log (job 293) | `docs/views.md` (Views) |
| 365-401 | second: Current view | `docs/views.md` (Views) |
| 402-436 | second: Calendar | `docs/views.md` (Views) |
| 437-457 | second: Exchange link | `docs/views.md` (Views) |
| 458-460 | top: Data is plain, except sensitive notes | `CLAUDE.md` (Data is plain, except sensitive notes) |
| 461-465 | top: Owner-only files | `CLAUDE.md` (Owner-only files) |
| 466-559 | top: Sensitive notes | `docs/sensitive-notes.md` (Sensitive notes) |
| 469-472 | second: Top-level only | `docs/sensitive-notes.md` (Sensitive notes) |
| 473-478 | second: Core (managed, no crypto) | `docs/sensitive-notes.md` (Sensitive notes) |
| 479-481 | second: Command line | `docs/sensitive-notes.md` (Sensitive notes) |
| 482-493 | second: File format (`SealedNote.cs`, v1) | `docs/sensitive-notes.md` (Sensitive notes) |
| 494-509 | second: Keys (`IKeyStore`) | `docs/sensitive-notes.md` (Sensitive notes) |
| 510-517 | second: Recovery file (`RecoveryFile.cs`) | `docs/sensitive-notes.md` (Sensitive notes) |
| 518-532 | second: Actions (`DesktopActions`, the only write path) | `docs/sensitive-notes.md` (Sensitive notes) |
| 533-538 | second: Open and lock | `docs/sensitive-notes.md` (Sensitive notes) |
| 539-544 | second: UI | `docs/sensitive-notes.md` (Sensitive notes) |
| 545-552 | second: Rules (tests) | `docs/sensitive-notes.md` (Sensitive notes) |
| 553-557 | second: Not covered | `docs/sensitive-notes.md` (Sensitive notes) |
| 558-559 | second: Manual checks (no test can cover them) | `docs/sensitive-notes.md` (Sensitive notes) |
| 560-580 | top: Suite Pro | `docs/context-pro.md` (Context Pro) |
| 581-633 | top: Note history | `docs/note-history.md` (Note history) |
| 634-636 | top: How it runs | `CLAUDE.md` (How it runs) |
| 637-886 | top: Storage (Core) | `docs/storage.md` (Storage) |
| 638-678 | second: Notes | `docs/storage.md` (Storage) |
| 679-695 | second: Subpages | `docs/storage.md` (Storage) |
| 696-712 | second: Templates | `docs/storage.md` (Storage) |
| 713-747 | second: Attachments | `docs/storage.md` (Storage) |
| 748-886 | second: Todos | `docs/storage.md` (Storage) |
| 887-889 | top: New features are desktop-only. | `CLAUDE.md` (New features are desktop-only) |
| 890-995 | top: Command line (scriptable) | `docs/cli.md` (Command line) |
| 995-995 | second: Removed secret option (job 273) | `docs/cli.md` (Command line) |
| 996-1037 | top: Stack | `CLAUDE.md` (Stack); its editor-bundle detail ("Code in notes" to "`EditorBundle.Settled` waits for a promise.") to `docs/desktop-editor.md` (Code in notes, theme and test hooks); its `DEPENDENCIES.md` sentence to `CLAUDE.md` (Packages) |
| 1038-1038 | top: Build | `CLAUDE.md` (Build) |
| 1039-1043 | top: Strong name | `docs/release.md` (Strong name) |
| 1044-1049 | top: Package lock files | `docs/release.md` (Package lock files); the rule also quoted in `CLAUDE.md` (Packages) |
| 1050-1050 | top: Test command | `CLAUDE.md` (Test command) |
| 1051-1064 | top: Hang timeout (job 491) | `docs/release.md` (Hang timeout) |
| 1065-1072 | top: Tests under load (job 539) | `docs/release.md` (Tests under load) |
| 1073-1083 | top: CI | `docs/release.md` (CI) |
| 1084-1211 | top: Release | `docs/release.md` (Release) |
| 1103-1118 | second: Draft, then publish | `docs/release.md` (Release) |
| 1119-1129 | second: Retries (job 521) | `docs/release.md` (Release) |
| 1130-1138 | second: Versions | `docs/release.md` (Release) |
| 1139-1159 | second: What ships | `docs/release.md` (Release) |
| 1160-1171 | second: Channels and updater | `docs/release.md` (Release) |
| 1172-1201 | second: Signing (macOS only) | `docs/release.md` (Release) |
| 1202-1205 | second: Pruning | `docs/release.md` (Release) |
| 1206-1211 | second: Rules | `docs/release.md` (Release) |
| 1212-1212 | top: Run | `CLAUDE.md` (Run) |
| 1213-2509 | top: Layout | `docs/layout.md` (Layout) (the heading line; children below) |
| 1214-1215 | second: `Context.slnx` | `docs/layout.md` (Layout) |
| 1216-1229 | second: `src/Context.Core/` | `docs/layout.md` (Layout) |
| 1230-1236 | second: Data step in Core, drawing in the front end | `CLAUDE.md` (Data step in Core, drawing in the front end) (now a top-level bullet) |
| 1237-1241 | second: `src/Context/` | `docs/layout.md` (Layout) |
| 1242-2417 | second: `src/Context.Desktop/` | `docs/desktop.md` (Desktop project), continued in `docs/desktop-editing.md` (Editing), `docs/desktop-pages.md` (Pages) and `docs/desktop-features.md` (Review dates) (split at its bold paragraphs, one `##` heading each) |
| 2418-2486 | second: Desktop rules | `CLAUDE.md` (Desktop rules) (now a top-level bullet) |
| 2487-2497 | second: `tests/Context.Tests/` | `docs/testing.md` (Test projects) |
| 2498-2509 | second: `tests/Context.Desktop.Tests/` | `docs/testing.md` (Test projects); its wait rule also quoted in `CLAUDE.md` (bUnit wait rule) |
| 2510-2528 | top: Style | `CLAUDE.md` (Style) |
| 2511-2512 | second: `Cli` | `CLAUDE.md` (Style) |
| 2513-2517 | second: Text from disk or other outside | `CLAUDE.md` (`SafeText.Clean`) (now a top-level safety bullet; Style points to it) |
| 2518-2518 | second: File-scoped namespaces, `internal sealed` unless a | `CLAUDE.md` (Style) |
| 2519-2520 | second: No primary constructors anywhere (classes, structs | `CLAUDE.md` (Style) |
| 2521-2522 | second: Private fields are camelCase **without** a | `CLAUDE.md` (Style) |
| 2523-2524 | second: No `var`: always write the explicit | `CLAUDE.md` (Style) |
| 2525-2526 | second: `.editorconfig` | `CLAUDE.md` (Style) |
| 2527-2527 | second: `Run` | `CLAUDE.md` (Style) |
| 2528-2528 | second: No new NuGet packages without a | `CLAUDE.md` (Style) |
| 2529-2530 | top: Git | `CLAUDE.md` (Git) |

## Dropped

Every distinct backtick span of the old file appears in the new `CLAUDE.md` or in a `docs/*.md` file, so no span is
dropped and this table has no rows.

| Kind | Span | Reason |
|------|------|--------|
