# Storage (Core)

Read this before you change how notes, subpages, templates, attachments or todos are stored on disk.

## Storage

- **Storage (Core):**
  - **Notes:** `NoteStore` keeps each note as a top-level `<Title>.md` file in its root folder
    (`NoteStore.DefaultFolder()` = `<ApplicationData>/Context`; the folder is created on the first
    write, never by a read). A new note's content is `# <Title>\n` (UTF-8, no BOM), written with `FileMode.CreateNew`.
    Titles are validated (`NoteStore.ValidateTitle`: no `/ \ :`, invalid file-name or control chars,
    no leading `.`, at most 100 chars, no Windows reserved name (CON, PRN, AUX, NUL, COM1-9, LPT1-9, also before a dot), no trailing `.` or space) after `NoteStore.NormalizeTitle` trims them and strips any trailing
    `.md` (ignoring case), so the title `x.md` creates `x.md`; typed note names (`note show`, `export`) are only matched against `List()` (as typed first, then with
    one `.md` stripped), never turned into a path. Note text is plain text to both front ends, never parsed as markup.
    Job 897: `ValidateTitle` also refuses a title with an invisible character (`SafeText.HasInvisible`) with
    `A note title can't contain invisible characters.`, so every new name (create, rename, a new subpage, a new
    `[[link]]` note, a mention) is refused. Existing files keep working: listing, templates, attachments, recent
    notes, moving and the subpage checks use `NoteStore.ValidateStoredTitle` (the same rule without that check), and
    `Save` checks the invisible rule only when it creates the note.
    Listing (job 275, top level, every child level and `ListSensitive`) enumerates with `MatchCasing.CaseInsensitive`,
    so `Upper.MD`, `Parent/Child.Md` and `Secret.CTXS` are listed on every OS, and leaves out every entry that is a link
    (`NoteStore.IsLink`) or has the `Directory` or `Device` attribute, so a note symlink (for example to
    `~/.ssh/id_rsa`) is never listed, found or read; a FIFO `x.md` stays listed and reads as `""`.
    Device names (job 895): `BoundedFile.Read(path, maxBytes)` refuses, before it touches the file, a path that starts
    with `\\.\` or `\\?\` (also `//./` and `\??\`, `\` and `/` in any mix) and a file whose name is CON, PRN, AUX,
    NUL, COM1-9 or LPT1-9 (also the superscript forms `ValidateTitle` refuses), with any extension and in any case,
    with the existing `Not a regular file.` error, even when the file does not exist. The note lists (`IsPlainFile`,
    top level, child levels and `ListSensitive`), attachments, note history, the Logseq import (skipped as
    `NotRegular`) and the journal's folder listing leave such files out. One pure rule decides
    (`DeviceNames.IsDevicePath`, no file system), the same on every OS, so a `con.md` on macOS or Linux no longer
    opens or lists either. `Read(note)` is
    `DecodeText(BoundedFile.Read(path, NoteStore.MaxNoteBytes))` (`MaxNoteBytes` = `MaxEditBytes`, 5 MB, the one note
    limit for the index, `PageTypes.Load`, `PersonAliases` and the CLI); over it, it throws `FileTooLargeException`, and
    `note show` / `export` print `Can't read <name>: it is over 5 MB.`
    `context note show` on an unreadable note answers `Can't read <name>.`
    `context export <note> <path>` writes the note's plain
    text (UTF-8, no BOM, `FileMode.CreateNew`) outside the root (`NoteStore.Contains` resolves links and compares
    ordinally; a match only when case is ignored counts when the root's file system ignores case: job 298, internal
    seams `IgnoresCase(path)` (default probe: flip one ASCII letter in the deepest existing folder, or the nearest
    folder above with a letter, and ask `SameEntry(original, flipped)`: same real path and the folder above doesn't list
    both spellings) and `SameEntry`; no letter, or an IO/access error, answers true). Job 972: on macOS only (internal
    seam `IgnoresNormalization`, default `OperatingSystem.IsMacOS`) `Contains` first normalises both resolved paths to
    NFC, so `Café` in NFC and in NFD is one path; invalid UTF-16 is compared unchanged, and the case rule still
    probes the root as spelled. A note temp file
    (`NoteStore.TempPath(folder, title)`, used by `Save`, `CreateWithText` and `SaveIfUnchanged`) is
    `.{prefix}.md.{32 hex}.tmp` with the title cut to at most 64 UTF-8 bytes on a whole-rune boundary
    (`MaxTempPrefixBytes`), so a long multi-byte title stays under the 255-byte file name limit. `context import <path>` reads a
    file outside the root (at most 5 MB, never changed) and stores it as the note
    `NormalizeTitle(file name)` via `NoteStore.Save` (create, or replace an existing note through temp + move);
    the answer says to delete the source. Job 385: both front ends first refuse a source whose file name doesn't end
    in `.md` ignoring case (`NoteStore.IsImportSource`; `Can't import a file that isn't .md: <path>`), and
    `ReadImport` throws `SpecialImportFileException` (not an `IOException`) for a file that reports length 0 (an empty
    file, a FIFO, `/dev/null`; never opened, so a FIFO never blocks) or reads empty: `Can't import an empty or special
    file: <path>`. Job 927: it opens through `RegularFile.Open` (no-follow, the handle checked), so a source whose last
    part is a symbolic link, or that is no regular file once opened, throws it too. `Save(title, content, createOnly: true)` never replaces: an existing plain note (ignoring case), also
    one that appears before the move (`File.Move(overwrite: false)`), throws `NoteTakenException` (an `IOException`
    with the note's `Name`) and changes nothing; the test hook `BeforeSaveMove` runs just before the move, after which
    `Save` checks the sensitive names again (`NoteExistsException`). The CLI still replaces without asking. The desktop does both through `DesktopActions` (see Import and export).
    `Rename(name, newTitle)` finds `name` through `TryFind` (never a path), normalizes and validates `newTitle` like
    `Create` (`ArgumentException` with the `ValidateTitle` text), throws `NoteExistsException` when another note has
    that title ignoring case (a case-only rename of the same note is allowed), moves the file with
    `File.Move(..., overwrite: false)` (bytes and `# Title` line unchanged; `[[links]]` elsewhere and the title line are not rewritten here; the desktop `RenameNote` does that, job 353) and
    returns the new `NoteInfo`, the note itself when the title is exactly its name (nothing written), or `null` when no
    note matches. `Delete(name)` deletes the file `TryFind(name)` found and returns true, else false (nothing deleted,
    never anything outside `List()`). There is no trash; only the desktop uses them (no command-line command).
  - **Subpages** (job 152): the children of `X.md` are the `*.md` files (extension in any case, no links, job 275) in the folder `X/` next to it (exact case
    first, then ignoring case), recursively. `NoteInfo` has `Name` (`Parent/Title`, `/` on every OS), `Title` (last
    segment) and `Parent` (null at the top level). `List()` is depth-first: siblings by title ignoring case, then
    exact, each note followed by its subpages. Never read or listed: a folder that is a symlink or reparse point (so
    no loops and no way out of the root), starts with `.`, is the top-level `calendar/`, or has no matching `.md`;
    a child whose title fails `ValidateTitle` or whose full name is over `NoteStore.MaxNameLength` (400). Below the
    top level a folder that can't be read lists as empty. `TryFind` matches against `List()` names only (paths,
    `..` and `\` find nothing). `CreateChild(parent, title)` writes `<parent folder>/<title>.md` with `# <title>\n` (the overload `CreateChild(parent, title, body)` appends `body`)
    (`CreateNew`, creating the folder); `ArgumentException` for a bad title, a missing parent, a `calendar`
    top-level ancestor or a name over 400, `NoteExistsException` for a sibling with that title. `Rename` changes only
    the last segment and moves the child folder too; `Move(name, newParent?)` (null or blank: top level) moves the
    note and its subtree, refusing a move under itself or a subpage, under `calendar` or over 400 characters. Both
    never overwrite (`File.Move` then `Directory.Move`; when the folder move fails the file is moved back and the
    exception propagates; `BeforeFolderMove` is the test hook) and check clashes against siblings (at the top level
    also sensitive names). `Descendants(name)` counts the notes below; `Delete` removes the note and every listed
    descendant, then only the child folders that are now empty. `SaveIfUnchanged` writes its temp file in the
    note's own folder, named after `Title`. `Save` (import) and `Create` stay top-level only.
    Re-checks at the act (job 617): on the paths without a journal edit, `CreateChild`, `Rename`, `Move` and `Delete`
    check again right before each write, move or delete that the note's file is still a plain file (no link) and
    that every folder from below the root down to the folder written, moved or deleted in is a real folder (no link,
    `IsLink`; the root itself is the user's choice); a moved child folder must still be a real folder. A failed
    re-check throws `NoteChangedException : IOException` (`Name`: the note, for `CreateChild` the parent) after the
    usual roll-back (the file moved back, a folder the call created removed); a roll-back or a cleanup never goes
    through a changed folder. Test hooks: `BeforeChildWrite` (after the child folder exists, before `OpenNew`),
    `BeforeFileMove` (before `File.Move`), `BeforeFolderMove`, `BeforeDeleteFiles`, `BeforeDeleteFolders` (after the
    file deletes, before the child folder cleanup, which re-checks each folder itself and skips a changed one). The
    journal path keeps its own checks. After a subpage moved away, `Move` (both paths, also
    `NoteAttachments.MoveWithNote`) removes its old level folder when it is now empty (`RemoveOldLevel`: never the
    root, never a folder that still holds a `.history`, an `.attachments` or any file). `FindEntry`, `TryFindSensitive` and `Find` share one name rule,
    `NoteStore.Match`: the exact name first, then the first one ignoring case.
  - **Templates** (job 165, `NoteTemplates.cs`): `NoteTemplates(NoteStore)`. `List()` gives the titles of the regular
    `*.md` files directly in `<root>/templates/` (job 166: the `.md` extension matched ignoring case on every OS, through
    `EnumerationOptions` with `MatchCasing.CaseInsensitive`, `AttributesToSkip = 0`, `IgnoreInaccessible = false`)
    that pass `ValidateTitle` (sorted ignoring case, then ordinal; no
    subfolders, `.ctxs`, links/reparse points or names starting with `.`; a missing, linked or unreadable folder is
    empty, nothing created). `TryRead(name, out text)` (`TemplateReadKind` `Found`/`Missing`/`Unreadable`/
    `TemplatesSensitive`) normalizes the name (`NormalizeTitle`), matches it against `List()` only (exact, then ignoring
    case; never a path), refuses when the top-level `templates` is sensitive, and reads through `BoundedFile` at
    `MaxEditBytes` (BOM dropped). `Fill(text, title, localNow)` replaces `{{date}}` (`yyyy-MM-dd`), `{{time}}` (`HH:mm`,
    invariant) and `{{title}}` in one pass (inserted literally; any other `{{...}}` kept, line endings kept, a leading
    BOM dropped). `Prepare(title, template, localNow)` returns a `TemplateNote` (`TemplateNoteKind` `Ready`,
    `InvalidTitle`, `Exists` (plain or sensitive, ignoring case; checked before the template is read),
    `TemplatesSensitive`, `Missing` with `Templates`, `Unreadable`, `TooBig` over `MaxEditBytes`); it never writes, the
    front ends write the `Ready` text through `CreateWithText` (exact bytes, no `# title` line added). Texts (both front
    ends): `No template called <name>. Templates: <a>, <b>.` / `No template called <name>. Add one as templates/<name>.md.`,
    `Can't read template <name>.`, `Template <name> is too big.`, `templates is sensitive, so its templates can't be used.`,
    plus the `CreateNote` title texts. Job 1181: `Prepare` drops the `template-for::` line (`WithoutTemplateFor`), and
    `Save(title, content, createOnly)` saves a template as `templates/<title>`, creating the `templates` note (its
    heading only) when it is missing.
  - **Daily note template** (job 1181, `DailyNoteTemplate.cs`): a template in `templates/` (a direct child, the parent
    compared ignoring case) whose first `template-for:: daily notes` attribute line (`AttributeParser.ParseLine`, the
    value compared ignoring case and trimmed) declares it is the graph's template for new daily notes. `Find(notes)`
    reads at most `MaxChecked` (100) templates in `List()` order, each through `BoundedFile` at `MaxEditBytes`, and
    gives a `DailyTemplateLookup`: the one text, or a `DailyTemplateProblem` (`DailyTemplateKind` by the order
    `TemplatesSensitive`, `Several`, `Unreadable`, `UnknownValue`; the names raw, the front ends clean them) and the
    standard note. An unreadable template is skipped when another one matches. `Compose(template, day, localNow,
    sections)` fills `{{date}}`, `{{time}}`, `{{title}}` like `Fill`, and `{{appointments}}`/`{{todos}}` with the
    `DailyNote.SectionLines` of the standard note (read only when used, never expanded again); `{{habits}}` and every
    other token stay; the `template-for::` line is dropped. The editor draws a kept `{{habits}}` line of a daily note
    as the habit ticks of that day (job 1182, [habits.md](habits.md)); the note's text keeps the token.
    `SecondTemplate(notes, arriving, notCounted)` and `SecondTemplateAfterMove` give the first template's name when a
    write would make a second declaring template;
    every writing front end refuses it with `Template <first> is already for daily notes, and a graph has only one.
    Change or remove the template-for:: daily notes line.` and writes nothing. A second one that arrives outside
    Context is not refused; the next daily note then gets the standard sections and the `Several` text.
  - **Attachments** (job 177, `NoteAttachments.cs`, desktop only): images (PNG, JPEG, GIF, WebP), PDFs and (job 384) Excalidraw drawings live in
    `<level folder>/.attachments/<name>` (the folder of the note file; `List()` never lists it, it starts with `.`).
    `CleanName` is the one stored-name rule (last segment, lower-case `[a-z0-9]` extension, stem `[A-Za-z0-9_-]` with
    `-` runs collapsed, leading `-` trimmed, cut to 100, trailing `-` trimmed, `attachment` for an empty or
    `ValidateTitle`-refused stem); `IsStoredName` checks that shape on a name itself; `ClashName(stem, n)` makes
    `-2`..`-99` within 100. `Sniff` takes the type from magic bytes and requires the matching extension (no SVG/HTML); a `.excalidraw` name is `Excalidraw` only when its bytes are one JSON object (optional BOM, depth at most 64, nothing after it) whose top-level `type` is the string `excalidraw` (`MimeOf` `application/json`, not `IsImage`, linked as `![..](..)`).
    `Add(note, fileName, bytes)` (at most `MaxBytes` 10 MB; a note in `List()`; `.attachments` no link) writes a
    `0600` temp file in the folder, then a no-overwrite move, never touching the note or `context.db`.
    An import (job 597, `DesktopActions.ImportNote`) stores each local image its file references through `Add` (see
    [desktop-pages.md](desktop-pages.md#import-and-export)).
    A LogSeq graph import (job 662, `LogseqImport.ImportGraph`) stores the files its pages link inside the graph's
    `assets/` folder the same way (see [desktop-pages.md](desktop-pages.md#logseq-import)).
    A dropped mail file (job 1002, `DesktopActions.ImportMail`) stores its attachments the same way, so they live in
    `mail/.attachments/` (see [desktop-features.md](desktop-features.md#mail-files-eml)).
    `TryResolve(note, src)` accepts only `.attachments/<stored name>`, a regular file inside the root, no link, at
    most `MaxBytes`, passing `Sniff`. `ImageSources(text)` (at most 20) and `LinkedNames(text)` (ordinal, followed
    by `)` or a space, code included) never read files; both look only `MaxScannedName` (111, `MaxExtensionLength` 10 for `excalidraw`) characters past each
    marker and keep distinct names in a `HashSet`, so a crafted note is scanned in linear time. A note linking more
    than `MaxLinkedNames` (100) names keeps every attachment: a `MoveWithNote` to another level changes nothing and
    throws `AttachmentMoveException` (the Failed text; a note never moves without its attachments) and `RemoveUnlinked`
    removes nothing (so `KeptBySiblings` never runs names x sibling bytes unbounded). `MoveWithNote(name, newParent)` (only `DesktopActions.MoveNote`)
    copies each resolved linked file into the target level (Add rules, clash `-N`), moves the note with `Move`,
    rewrites only renamed `](.attachments/<old>` byte for byte (CRLF/BOM kept, no history version), then deletes the
    sources no remaining sibling links; any failure before that undoes everything (`NoteExistsException` and
    `ArgumentException` rethrown unchanged, else `AttachmentMoveException`; `BeforeMoveStep` `copy`/`move`/`rewrite`/
    `cleanup` is the test hook); a failed cleanup only leaves sources. `KeptBySiblings`: a sibling (same `Parent`)
    keeps a name its file text contains ignoring case; an unreadable or oversized sibling, or any sensitive note at
    the top level (never read), keeps all. `DeleteNote` reads `LinkedNamesOf` first, passes `removeAttachments: true`
    to `Delete` (each deleted child folder's `.attachments`, never through a link) and then calls `RemoveUnlinked`
    (never throws). `DesktopActions.AttachFiles(name, count, files)` (one line per file in `ActionResult.Attached`,
    more than 10: `Drop at most 10 files.`; sensitive: `Attachments can't be added to a sensitive note.`, no key-store
    call) and `OpenAttachment(name, src)` (a `TryResolve` PDF to the launcher; a drawing (`NoteAttachments.IsDrawingSrc`) only when the plain note's text lists it in `DrawingSources` and it resolves as `Excalidraw`; else `Can't open <name>.`).
    **Deleting an image** (job 691): the editor (`view.js` `imageView`) draws an attachment image with a URL (`src`
    `^\.attachments\/[^/\\]+$`, not a drawing) as `span.image` with the `img` and `button.image-delete` `Delete image`
    (`aria-label` `Delete <alt>` or `Delete image`), which `editor.css` shows only while the image is node-selected
    (`selectNode`/`deselectNode` toggle `selected`); a placeholder, a drawing and any other image render as before.
    The button, or Delete on the node-selected image, only calls `OnDeleteImage(src, pos)` (no transaction);
    `EditorInterop` raises `ImageDeleteAsked`, `NoteEditor.OnDeleteImage` passes it on for a plain note, and `Main`
    asks `Delete image <name>?` (`The link leaves the note. The file is deleted only when no other note or kept
    version uses it.`, `Delete`/Cancel; Cancel or Esc changes nothing). On confirm `NoteEditor.RemoveImageAsync` calls
    `ContextEditor.removeImage(element, src, pos)`, which removes the node in one undoable transaction only while it
    is still that image (else red `The image changed. Nothing was deleted.`); then `SaveFirstAsync` (a failed save
    keeps the file) and `DesktopActions.DeleteImage(name, src, confirmed)` (Refused without a confirmation). Its
    `NoteAttachments.DeleteUnused(note, src)` (never throws) deletes the file only when `TryResolve` accepts it as an
    image of a plain note and the note's saved text and every kept plain version of each `.md` note in its level
    (itself included) lack the name ignoring case, with no sensitive note at the top level for a top-level note:
    Done `Deleted <name>.`, then `.attachments` goes when empty. A user keeps it: Done `The image is removed. Its
    file stays because another note or a kept version uses it.` Anything it can't check (a refused source, a
    sensitive note, an unreadable or oversized sibling or version, an I/O failure; no key-store call) keeps it: Done
    `The image is removed. Its file could not be checked, so it stays.` A journal-bound note's file goes through
    `DiscardUnlinked` and the edit's commit; any other only as a regular stored-shape file, never through a link.
    A save keeps the previous text, still linking the image, as a version unless one was kept within
    `AutoVersionGap`, so the file often stays until that version is gone. Test hooks `imageKeyJson`,
    `removedImageJson`.
    **Pasted pictures** (job 435): `DesktopActions.PasteImages(name, count, files)` has `AttachFiles`' rules (shared `AttachEach`) but names each file `paste-yyyyMMdd-HHmmss.<ext>` from `localNow` (clash `-2`.. through `Add`), `<ext>` from the sniffed bytes (`png`, `jpg`, `gif`, `webp`; anything else, SVG and PDF included, `AttachUnsupportedText`), never the clipboard's name; `EditorInterop.OnPasteImages` raises only `ImagesPasted`, `NoteEditor.OnPasteImages`, `Main.AttachPasted` then `ShowAttachedAsync`.
    **Drawings** (job 384, `ExcalidrawSvg.cs`): `NoteAttachments.DrawingSources(text)` is `ImageSources`' scan for `.excalidraw` sources (at most `MaxInlineDrawings` 20; `ImageSources` never holds one). `ExcalidrawSvg.Render(bytes)` (pure, never throws) draws the non-deleted `rectangle`, `ellipse`, `diamond`, `line`, `arrow` (fixed head), `freedraw` and `text` elements in order (fields `x y width height angle points strokeColor backgroundColor strokeWidth opacity text fontSize textAlign`; any other type, `files` and frames skipped; viewBox = bounds + 10), writing only `svg g rect ellipse polygon polyline path text tspan`, no `href`/`style`/`on*`, colours only `#rgb`/`#rrggbb`/`#rrggbbaa` or 1-20 lower-case letters (else stroke `#1e1e1e`, fill `none`), numbers finite and clamped to ±1e6 (else the element is skipped), arrowheads inside the bounds, text XML-escaped (controls dropped; a lone surrogate escape skips the element); `null` for bad JSON, depth over 64, no `elements` array, over 5000 elements, 5000 points in one or 100,000 in all, or an SVG over 5,000,000 chars. `DesktopState.InlineImages` adds each rendering drawing as `image/svg+xml`; `AttachFiles` inserts a rendering drawing as an image of its SVG, else a plain link. The editor (`view.js` `isDrawingSrc`, `^\.attachments\/[^/\\]+\.excalidraw$`) draws a drawing with a URL as `span.drawing` with the `img` and `button.drawing-open` `Open in Excalidraw` (`aria-label` `Open <alt> in Excalidraw`), whose click only calls `OnAttachment(src)` (no transaction); test hooks `isDrawingSrc`, `imageViewTest(editor)`. Context never writes a drawing file; it is redrawn when the note is reopened. The page
    makes one `OnDrop(count, files)` call per drop, gets `insertAttachment` per stored file and shows images from
    `blob:` URLs built from the bytes `NoteEditor` passes to `mount` (none for a sensitive note); the bundle blocks
    window `dragover`/`drop` at load. At load it also registers one window `contextmenu` listener that calls
    `preventDefault` unless the target's `closest('input, [contenteditable="true"]')` is non-null (job 224), so app
    surfaces show no browser menu while inputs and the editor keep the text menu; `Program.cs` never uses the
    platform's context-menu switch (it would remove the text-field menu too), and `DevTools` is `true` only under
    `#if DEBUG`, so Release builds never offer Inspect or dev tools.
  - **Todos:** `TodoStore` keeps the list in `<root>/todos.json` (same root as notes; System.Text.Json,
    camelCase, UTF-8 no BOM). `List()` gives the **open** todos sorted by `Due`, then untimed before timed, then `Time`, then `Created`
    (UTC), then file order. A done todo (job 159) stays in the file with `done` (UTC date-time, an offset converted and no zone taken as UTC on read; `TodoItem.Done`, written only when set,
    so a list without done todos has the same bytes as before; absent or `null` = open; any other non-date-time value
    makes the file unreadable like a bad `due`). `ListDone()` sorts the done ones by `Done` descending, then `Created`,
    then file order. `Add`/`Migrate` keep done todos; ids and `DerivedId` cover both (`done` is not in the key). An
    older build shows done todos as open again and drops the marker on its next write (the user's choice). Writes go to
    a temp file in the root, then `File.Move(..., overwrite: true)`; a file that can't be read or parsed
    throws `TodoStoreException` and is never overwritten. Each `TodoItem` has a `Guid Id` (stored as `id`, never
    shown to the user; new ones from `Guid.NewGuid` or the injected `newId`). A todo stored without an id (files from
    before ids), or with an empty or repeated one, gets `TodoStore.DerivedId` (SHA-256 of created, due, text and its
    rank among identical todos). A **bad id** (job 151: an `id` that is not null and not a string System.Text.Json reads
    as a `Guid`, e.g. `"nope"`, `""`, `42`, `true`, `{}`, `[]`; read as a raw `JsonElement`) counts as missing and gets
    the derived id too; it never makes the file unreadable (bad `text`, `due` or `created` still do).
    Reads never write; instead `TodoStore.Migrate()` runs once at start (the desktop
    before the watcher and first refresh; the CLI commands `todos`, `todo add`, `todo done`, `current` and `review` before their
    first read) and writes the derived ids into the file when any is missing, empty or repeated (returns `true`), else
    writes nothing; a missing or unreadable file is never written and `Migrate` never throws. `Migrate(out int badIds)`
    (used by the CLI; `Migrate()` calls it) also gives the number of bad ids it replaced, 0 whenever nothing was
    written. Derivation on read stays the fallback for a file changed while the app runs, and an older build that
    drops the ids gets the same ids written again on the next start. `Complete(TodoItem shown)`
    sets `Done` from the clock on the open todo with the shown todo's id, text (ordinal) and due date in one read and
    write and returns it, or returns `null` and writes nothing, the archive step neither (unknown id, already done, or
    its text or due date changed since it was shown; job 940). Notified, status, priority, time, repeat, meeting and
    created are not compared; there is no `Complete` that takes a bare id. Done todos are never shown or
    pruned anywhere but the person page.
    **Reopen** (job 1077): `Complete(item, today, out next, out wasActive)` also gives whether the todo was active, and
    `Reopen(done, wasActive, next)` takes that completion back in one read and one write: the stored todo with the id,
    text, due date and done time of `done` is open again with every field as before. `next` (the todo added for a
    recurring one) goes only when the stored one still equals it in every field, else `TodoReopenResult.NextStayed`;
    `NotFound` (gone, open, or not as the completion left it) writes nothing. Only the desktop's Undo calls it.
    **Archive** (job 361): every write (`Add`, `Complete`, `Reopen`, `MarkNotified`, `MoveDue`, `Tie`, `SetActive`,
    `SetPriority`, `SetTextAndDue`, `Migrate` when it writes) moves each todo with `Done < utcNow - ArchiveAfter`
    (30 days, strictly) into `<root>/todos-archive.json` (`ArchiveFileName`, `ArchivePath`; same JSON format; an id
    already there is replaced in place, else appended; a missing archive is created). The archive is written first
    (temp + move, `PrivateFile`), then `todos.json`; a failed archive write keeps those todos in `todos.json` and the action
    succeeds; a failed `todos.json` write throws as before (the todo is then in both files). A write with nothing to
    move never touches the archive. An archive that can't be read, is over `MaxArchiveBytes` (20 MB, through
    `BoundedFile`), or has an entry without a valid `done` is never written and nothing moves; neither is a merged
    archive that would be over the cap. `ListAllDone(out archiveUnreadable)` gives both files' done todos in
    `ListDone` order (then `todos.json` before the archive), a todo in both once as its `todos.json` copy; a bad
    archive gives only `todos.json`'s and sets the flag. `ListDone` stays `todos.json` only, so `context todos`,
    current, review, standup, the done log and search never read the archive. `BeforeWrite` (internal init, the target
    path) is the test hook. `DataWatcher.IsRelevant` includes it.
    **Write lock** (job 614): every writer (`Add`, both `Complete`, `Reopen`, `MarkNotified`, `MoveDue`, `Tie`, `SetActive`,
    `SetPriority`, `SetTextAndDue`, `Migrate`) holds `<root>/.todos.lock` (`LockFileName`, `LockPath`;
    `PrivateFile.OpenLock`, `FileShare.None`, `0600` off Windows, never written or deleted; job 920: opened through
    `RegularFile.Open` without following a link or blocking, so a link, FIFO or device as `.todos.lock` makes the
    writer throw `NotRegularFileException` (an `IOException`, `Can't use <LockPath>: it is not a regular file.`) at
    once, with no retry, no `WaitForLock` call and nothing written; `Migrate` returns `false`) from its read through its last write, archive
    included, and releases it in a `finally`, so writers in any process or store instance take turns, each on the
    latest list. `Add` creates the root first; the other writers lock only when the root exists (a missing root still
    lists empty and creates nothing). Reads (`List`, `ListDone`, `ListAllDone`, `DueReminders`) take no lock. A held
    lock is tried `LockAttempts` (100) times, `LockRetry` (50 ms) apart (about 5 s; `WaitForLock`, internal init, is
    the test hook, default `Thread.Sleep`), then the writer throws `TodoStoreBusyException` (`IOException`, not a
    `TodoStoreException`, message `todos.json is busy.`) having written nothing; `Migrate` returns `false` instead.
    Callers report it as a failed write (`DayEnd` `WriteFailed`, CLI `Can't write todos.json.`). The lock is advisory
    and dies with its process; `DataWatcher.IsRelevant` ignores it.
    **Recurring todos** (job 168): `TodoItem.Repeat` (`TodoRepeat?`, `TodoRepeat.cs`: `Daily`, `Weekly(DayOfWeek)`,
    `Monthly(1..31)`) is stored as the optional `repeat` string `day`, `monday`..`sunday` or `month-1`..`month-31`
    (written only when set, like `done`, so a list without recurring todos has the same bytes as before; not part of
    `DerivedId`; `Add`/`Migrate` keep it). Only those exact lower-case strings read (`TodoRepeat.TryParseStored`;
    `"Monday"`, `"week"`, `"month-01"`, `42`, `{}` make the file unreadable like a bad `done`). `TodoRepeat.Label` is the
    English marker text (`every day`, `every month`, `every Monday`). `TodoInput.TryParseRepeat(token, today, out
    repeat, out firstDue)` takes `day`, `month` (anchored on today's day of month) or an English weekday name, any case;
    first due is today, or the first date on or after today on that weekday. `TodoInput.NextDue(repeat, due, today)` is
    the first date after both `due` and `today` that fits (a month without day N uses its last day).
    `Complete(item, today, out next)` marks the todo done and, for a recurring one, appends the next open todo (same
    text and repeat, new id, `created` from the clock, `NextDue` as due) in the same write (a refused completion gives
    `next = null`); `Complete(item)` delegates with `DateOnly.MinValue`. An older build ignores `repeat` and drops it
    on its next write. `TodoPicker.NoTodosText` and `NoPickText(pick, shown)` are the picker's red lines for
    `context todo done` and `/done`.
    **Meeting todos** (job 287, `MeetingLink.cs`): `TodoItem.Meeting` (`MeetingLink(Uid, Start, Title)`: the event's
    Uid, the occurrence's local start to the minute, its one-line title cut to 200) is stored after `notified`, only when
    set, as `"meeting":{"uid":"…","start":"yyyy-MM-ddTHH:mm","title":"…"}` (not in `DerivedId`, so a list without
    meetings has the same bytes as before). A non-object, a missing/empty/non-string `uid` or one over
    `MeetingLink.MaxUidLength` (1000), or a bad `start` makes the file unreadable; a missing `title` reads as empty.
    `MeetingLink.For(appointment)` is `null` without a Uid or over 1000 chars (so a tie never writes an unreadable file);
    `Matches` needs the same Uid (ordinal) and start minute. `Add(text, due, repeat, time, meeting)`; `Tie(id, link)`
    sets `Meeting`, `Due = link.Day` and clears `Notified` on one open todo in one read and write (keeps `Time` and
    `Repeat`), else `null` and no write. `Complete` keeps `Meeting` on the done todo, the next of a recurring todo has
    none; `MoveDue`, `MarkNotified` and `Migrate` keep it. `MeetingLink.NextOccurrence(link, day, localNow)` reads the
    days from `link.Day` (or today, when later) through `link.Day + MaxSearchDays` (100) and returns the earliest
    appointment with the Uid starting after both `link.Start` and `localNow` on the first day that has one, else `null`;
    `Missing(link, appointmentsOfDay)`. The Uid is never shown; an older build drops `meeting` on its next write.
    **Status and priority** (job 657, `TodoPriority.cs`): `TodoItem.Active` (`bool`) is stored after `meeting` as the
    optional `"status":"active"` (`ActiveStatus`) and `TodoItem.Priority` (`TodoPriority?`: `High`, `Low`; `null` is
    normal) after it as `"priority":"high"` or `"low"` (`Stored()`; `Label()` gives `High`/`Low`), each only when set,
    so a list without them has the same bytes as before; neither is part of `DerivedId`. A JSON `null` reads as absent;
    any other `status` than `"active"` or `priority` than exactly `"high"`/`"low"` (`TryParseStored`; `"Active"`,
    `"normal"`, `42`, `{}`) makes the file unreadable. `SetActive(id, active)` and `SetPriority(id, priority)` change
    one open todo in one locked read and write and return it; an unknown or done id returns `null` and writes nothing,
    and the same value returns the todo without a write. `MarkNotified`, `MoveDue`, `Tie`, `Migrate` and the archive
    keep both; `Complete` keeps the priority and clears `Active` on the done todo, and the next of a recurring todo
    keeps the priority and is not active. `TodoFocus.Order(entries)` sorts a list stably by rank: active, high, normal
    (and note todos), low. An older build drops both on its next write.
    **Text and due date** (job 1089): `SetTextAndDue(shown, text, due)` changes both of one open todo in one locked
    read and write and returns it, only when the stored todo with the id is still open and has the shown text
    (ordinal), due date, time, repeat, meeting and created time; else it returns `null` and writes nothing. Status,
    priority and `Notified` are not compared and keep their stored values; a new due date clears `Notified` (as `Tie`
    does) and keeps `Meeting`. The same text and date return the todo without a write. It adds no field and checks no
    text: the length and emptiness rules are the caller's (`DesktopActions.EditTodo`).
    **Todos inside notes** (job 201, `NoteTodoParser.cs`, `NoteTodo.cs`): `NoteTodoParser.Parse(markdown)` gives a
    `ParsedNoteTodo(Line, Text, Due?, Raw, Now)` for each line outside fences (`TagParser.NumberedLinesOutsideFences`)
    that is optional spaces/tabs, `-`/`*`/`+`, one space, `GLATER` or `GNOW` (`NoteTodoParser.GlobalLater`/`GlobalNow`,
    Logseq's keywords with a `G` for global, job 602; `Now` true for `GNOW`; before 602 `{ }`, before 329 `[ ]`;
    upper case only), one space, then text; the first whitespace-delimited token
    `due:yyyy-MM-dd` (ASCII digits, a real date, not in a code span) sets `Due` and leaves the text, which is collapsed
    (`TagParser.Collapse`) and cut to `MaxTextLength` (1000, never inside a surrogate pair); an empty text is no todo;
    a topic line (`TopicParser.ParseLine` gives one, job 253) is no todo either. Job 329/602: `- LATER text` and
    `- NOW text` (`NoteTodoParser.Later`/`Now`, which `TopicParser` uses too) are local checkboxes that stay in their
    note: no todo view lists them; `ParseCheckboxes(markdown)` reads those lines by the same rules (used by the
    carry-over). Done forms: `GDONE` (`ParseDone`) and `DONE`. `NoteTodoParser.MarkerStart(line, out length, markers)`
    finds a keyword after the bullet. Job 330: `- [>] text` (`NoteTodoParser.CarryBox`, no Logseq keyword) is a
    checkbox carried to the next meeting, read only by `ParseCarried(markdown)` (same rules), never by
    `Parse`/`ParseCheckboxes`, so no todo view lists it. **Sub-bullets** (job 675): `Parse` (only it; `ParseCheckboxes`,
    `ParseCarried`, `ParseDone` and `ParseLine` give none) fills `ParsedNoteTodo.Children` with `NoteTodoChild(Depth,
    Text)` rows: the block is the lines after the todo, outside fences, up to the first non-blank line whose indent
    width (tab = 4, space = 1) is not greater than the todo's, or a fence line; blank lines don't end it. A block line
    that is `-`/`*`/`+`, one space, text is a child (text as written after the marker, keywords kept, trimmed,
    collapsed, cut to `MaxTextLength`; an empty one is skipped); other lines are skipped. `Depth` is 1 + the number of
    earlier children of the block with a smaller indent still open (a stack popping indents >= this one), capped at
    `MaxChildDepth` (6); at most `MaxChildren` (50) per todo. A nested `- GLATER x` is a child (`GLATER x`) and its
    own todo. `NoteTodo.Children` carries them; `NoteTodo` and `ParsedNoteTodo` compare `Children` element-wise in
    `Equals`/`GetHashCode`. Only the desktop lists show them; the CLI and MCP don't. The editor (`schema.js` `list_item` attrs `kind`: `"global"`
    for `GLATER`/`GNOW`/`GDONE`, `"local"` for `LATER`/`NOW`/`DONE`, `"carry"` for `[>]`; `now` true for an open
    `NOW`/`GNOW` item, li class `now`, `editor.css` a half-filled box `li.task.now > .task-box::before`, box
    `aria-checked` `mixed`; an old box `[ ]`/`[x]`/`{ }`/`{x}` still parses and is saved as its keyword
    (always unchecked; li classes `task local carry`, box `aria-label` `Next meeting`, `editor.css` arrow
    `li.task.carry > .task-box::before`), null for a plain item;
    `markdown.js` `TaskRe`/`taskPrefix`; `view.js` `taskRules` (typed keywords or old boxes), `toggleTask` (ticks to
    `DONE`/`GDONE`, unticks to `LATER`/`GLATER`) and `splitItemCommand` on Alt-Enter (a `LATER`/`GLATER` item; in the
    middle of a done task the second half stays `DONE`/`GDONE`) keep the kind; Enter on a task with text gives a plain
    item, a mid-split a plain second half (job 727; an empty task's Enter is unchanged); `cycleTask` on
    `Mod-Enter` cycles LATER -> NOW -> DONE -> LATER, G-forms likewise, test hooks `cycledMarkdown(markdown, index,
    times)` and `taskClassesJson(markdown)`) gives the li the
    classes `task global`/`task local` (plus `done`) and the box `aria-label` `Todo`/`Checkbox`; no line is tinted and
    there is no extra marker: a global item's bullet is drawn in the accent colour (job 730, see Bullets in
    docs/desktop-editor.md). Test hook `toggledMarkdown(markdown, index)`. Job 330: `toggleCarry`
    (`view.js`) turns an open local item `LATER` into `[>]` and back (null for any other item); a right click on the box
    (`contextmenu`, `preventDefault` only for such an item) or `Mod-Alt-n` (innermost task item; not handled elsewhere,
    so AltGr+N still types) runs it; every open local box has `aria-keyshortcuts` and a `title` naming both; ticking a
    `[>]` gives `DONE`, Alt-Enter in it a `LATER` item (Enter a plain one); typing `- [>] ` works as the other boxes. Test hook
    `carriedMarkdown(markdown, index)`.
    **Todo marker conversion** (job 329, `TodoMarkerConversion.cs`): `Run(store, history, utcNow)` once per data
    folder rewrites, in every `NoteStore.List()` note (`.md` only; `.ctxs` is never opened), each line outside fences
    that is `IsOldTodo` (`-`/`*`/`+`, one space, `[ ]`/`[x]`/`[X]`, one space, text, its open form a
    `ParseCheckboxLine`; no topic, no numbered list) to `{ }`/`{x}`: only those three characters change. Each note goes
    `ReadForEdit` -> `Convert` -> `SaveIfUnchanged(..., history)`; a note too large, unreadable, not strict UTF-8 (an
    invalid byte, a UTF-16/32 note: the save would re-encode it), failing to write or changed in between keeps its bytes and is in `Skipped`. Then it writes `<root>/.migrations/todo-braces`
    (`PrivateFile`, also when notes were skipped); while that record (file, folder or link) exists or the root is missing,
    `Run` reads and writes nothing (`Ran` false). `Report(result, clean)` gives `ChangedText` (`Changed <n> todo
    line(s) in <m> note(s) to - { }.`, only when a line changed) and one `SkippedText` (`Can't convert the todos in
    <note>.`) per skipped note. CLI (PR #33 round 8): `Cli.MigrateTodos` runs neither this conversion nor the Logseq
    migration below on any OS; they are left to the desktop app, which has the native real-path and handle checks the
    backup needs. Old box lines stay byte for byte and the todo commands don't see them, so while a note has a line
    either run would still change (`TodoNotationMigration.Pending`, read only: `TodoMarkerConversion.WouldChange`
    checks every converter whose record is missing in one pass, each note read once, and stops at the first change; no
    note is read once both records exist; unreadable notes count as unchanged) every todo command writes
    `TodoNotationMigration.OpenDesktopText` (`Some notes still have old todo boxes, which todo commands don't see.
    Open the Context app once to change them to Logseq notation.`) to stderr (stdout and the exit code unchanged).
    Desktop: `Program.cs` calls `DesktopActions.ConvertTodoMarkers()` once before
    `todos.Migrate()`; a non-empty report is offered through `DesktopState.OfferConversion`/`TakeConversion` and `Main`
    shows it in the status bar (accent when lines changed, red otherwise).
    **Logseq notation** (job 602, `TodoNotation.cs`, `TodoNotationMigration.cs`): `TodoNotationMigration.Run` runs
    right after the braces conversion with the same rules (`TodoMarkerConversion.Run(..., recordName, converter)`) and
    rewrites each bullet line's old box (`TodoNotation.ConvertLine`: `[ ]` -> `LATER`, `[x]`/`[X]` -> `DONE`, `{ }` ->
    `GLATER`, `{x}`/`{X}` -> `GDONE`, followed by a space or the line end; topic lines included; `[>]` and numbered
    lines stay); record `<root>/.migrations/todo-logseq` (first line `todo-logseq`); report `Changed <n> todo line(s)
    in <m> note(s) to Logseq notation. Originals in .migrations/todo-logseq-backup/; delete that folder once you're
    happy with the result.` plus the `SkippedText` lines.
    **Backup** (round 2): every note is read and converted first; then the bytes of every note about to change are
    copied, byte for byte, to `<root>/.migrations/todo-logseq-backup/<note path relative to root>` (`.md`, sub pages
    in their folders; folders 0700, files 0600 via `PrivateFile`; an existing copy from a failed run is deleted and
    created new with `CreateNew`, which follows no link; then, before any byte is written, the open copy's real path,
    read from its handle through a `RealPathReader`, must be `<real data folder>/.migrations/todo-logseq-backup/<path>`,
    else the backup fails and the empty file it made there is removed through its folder's handle while still open,
    only when that entry is still this file (`RealPathReader.RemoveCreated`); the desktop passes
    `JournalDirectory.RealPaths` (native, every OS), the only reader: Core has none, and a run without one fails the
    backup);
    unchanged, skipped and `.ctxs` notes are not copied. Only then are the notes saved. When any copy fails (a link on
    the way, a file in place of a folder, no space, no permission) no note changes and no record is written
    (`TodoMarkerConversionResult.BackupFailed`), the report is `TodoNotationMigration.BackupFailedText` (`Can't copy
    the notes to .migrations/todo-logseq-backup/, so no todo was changed to Logseq notation. Context tries again on
    the next start.`) and the next start retries. The note list skips dot folders, so the copies never show as notes.
    **Copies follow their note** (#602, `TodoBackupCopies.cs`): when `NoteStore.BackupPaths` is set (the desktop sets
    `JournalDirectory.RealPaths` in `Program.cs`; the command line, MCP and Core-only stores leave it null and never
    touch a copy), `NoteStore.Delete` removes the copy of every note in the deleted subtree after the note files are
    gone (the internal overload reports `backupLeft`), `DeleteSensitive` removes `<stem>.md` unless a plain note with
    that stem exists, `MarkSensitiveNow` removes `<Title>.md` once the sealed file exists, and `Rename`, the public
    `Move` and `NoteAttachments.MoveWithNote` move the copies of the note and its sub pages (`<rel>.md` and the
    `<rel>/` folder) to the new relative path after the edit commits. Each copy goes through the backup's link walk
    (`TodoMarkerConversion.HasLink`), is opened with `RegularFile.Open` (no link followed) and its handle's real path
    must be `<real data folder>/.migrations/todo-logseq-backup/<rel>` (`RealPathReader.Same`); only then is it removed
    by handle (`RealPathReader.RemoveCreated`). A move reads the bytes, creates the target new with
    `PrivateFile.OpenNew` (never over a copy already there, `0600`), checks its real path the same way and then
    removes the source by handle; on any failure the new file goes again and the copy stays at its old path, and the
    rename or move is still done with no extra line. Then each emptied folder up to (not including) the backup folder
    is removed, only a real folder with no link on the way. With no backup folder or no copy nothing is opened and
    nothing under `.migrations` is created. A copy left on a delete or seal sets `ActionResult.BackupLeft`, and the
    red status line becomes `Deleted <name>. ` / `Marked <name> sensitive. ` (or the plain-history-left line and a
    space) followed by `DesktopActions.BackupLeftText`:
    `The old plain copy in .migrations/todo-logseq-backup/ couldn't be removed.`
    **Restore**: quit Context, then copy the files in `.migrations/todo-logseq-backup/` back over the notes with the
    same relative path (e.g. `cp -R .migrations/todo-logseq-backup/. .` in the data folder); each note's history also
    keeps its old text. Delete the folder when it is no longer needed. Desktop `ConvertTodoMarkers` joins both reports
    with a space (Done when either changed a line and the backup did not fail, else Failed/red). So a pre-329 `- [ ]`
    todo ends up `- GLATER`. Import (`context import`, desktop `ImportNote`): `TodoNotation.ToGlobal(bytes)` makes every
    todo line outside fences global (`[ ]`, `{ }`, `[>]`, `TODO`, `LATER`, `GLATER` -> `GLATER`; `DOING`, `NOW`, `GNOW`
    -> `GNOW`; `[x]`, `[X]`, `{x}`, `{X}`, `DONE`, `GDONE` -> `GDONE`; a topic line becomes `LATER`/`DONE`); only strict
    UTF-8 (BOM kept) is changed, any other file is stored byte for byte. A file whose rewritten bytes exceed
    `NoteStore.MaxEditBytes` (5 MB; each keyword can add bytes) throws `ImportGrowsTooLargeException` and is refused:
    CLI exit 1 `Can't import a file over 5 MB with its todos as global todos: <path>`, desktop Refused/Invalid with
    `DesktopActions.ImportGrowsTooLargeText(path)` (same text); nothing is written.
    `TagIndex` stores them per plain note (`note_todos`); the note stays the only source. `NoteTodos.Load(store, index)`
    syncs and returns them. **Carried copies** (job 578): `TagIndex` also stores the done lines (`- GDONE`,
    `NoteTodoParser.ParseDone`, same rules as `Parse`) in `note_done_todos(note, line, text)`, and `NoteTodos()`
    passes its rows through `NoteTodos.DropCarriedCopies(open, done)`: a note is an occurrence when its name is
    `<page>/yyyy-MM-dd` (non-empty page, a real date, as in `MeetingCarryOver.Previous`); an open todo in occurrence
    `P/D` is left out when a later occurrence of the same page (ignoring case) has an open or done todo with the same
    `Text` (ordinal, so a differing `due:` alone is the same todo). The latest occurrence holding the text decides:
    open there, the todo shows once (with that line's due date); done there, nowhere. Nothing is written to the older
    notes, which keep their `GLATER`; deleting the latest copy brings the previous one back. Daily notes and other notes
    are never filtered and never hide anything; same-text lines in one note all stay. Every view that reads
    `NoteTodos()` (todo panel, Todos page, person page, board, briefing, `context todos`) shows the result;
    `NoteTodos.Merge(stored, notes)` gives the `TodoEntry` list both front ends show: by due date,
    on one date the `todos.json` todos first (`List()` order), then note todos by note name ignoring case, then ordinal,
    then line; undated note todos last. `TodoPicker.PickEntry(entries, query)` applies the `Pick` rules to that list.
    `NoteTodos.Complete(store, todo, history?)` (a Core write) re-reads the note (`ReadForEdit`), and only when line
    `Line` still parses to the same todo with `Raw` equal (ordinal) turns its `GLATER`/`GNOW` into `GDONE` and saves through
    `SaveIfUnchanged` (CRLF, BOM and every other byte kept; a change in between is `Changed`); results `Done`, `Changed`,
    `Missing`, `Failed`, texts `NoteTodos.ChangedText`/`MissingText`/`FailedText(note)`.
    `NoteTodos.Reopen(store, todo, history?)` (job 1077) is the reverse with the same checks, save and results: only a
    line that is still exactly the `GDONE` line `Complete` wrote becomes `Raw` again (`GLATER` or `GNOW`). Desktop:
    `DesktopSnapshot.NoteTodos`/`NoteTodosUnreadable` (filled by `DesktopState.Build` under the index lock after the
    current view), `DesktopActions.CompleteNoteTodo(todo)` (passes `HistoryStore`), `TodoPanel` shows the
    merged list (a note todo has no date span when undated and a `button.todo-note` with the note name that calls
    `OnOpen`, which `Main` binds to `RequestOpen`), the red `Can't read the note todos.` line for a bad `context.db`, and
    `No todos yet` only when both lists are empty and readable. Out of scope: the current view's `Due`, the review,
    person pages, the day's end, reminders, the palette's `/done`; sensitive notes are never read.
    **Timed reminders** (job 178): `TodoItem.Time` (`TimeOnly?`, stored as the optional `time` string, exactly
    `HH:mm` (`TodoStore.StoredTimeFormat`), ASCII, at most `23:59`) and `TodoItem.Notified` (`DateTime?`, UTC, stored as
    `notified` like `done`); both written after `repeat` only when set, so a file without them keeps its bytes; not
    part of `DerivedId`; any other `time` value or a non-date-time `notified` makes the file unreadable.
    `TodoInput.LooksLikeTime(token)` (1-2 ASCII digits, `:`, 2 ASCII digits) and `TryParseTime(token, out time)`
    (`0:00`-`23:59`). `DueReminders(localNow)` gives the open todos with a time, no `notified` and `Due` + `Time` <=
    `localNow`, in `List()` order (a missing file is empty, a bad one throws). `MarkNotified(ids)` stamps `notified`
    (UTC clock) on those still open and unnotified in one write and returns them in list order (none: no write, `[]`).
    `Complete` keeps both on the done todo; the next todo of a recurring one keeps `Time` without `Notified`.
    `MoveDue` keeps `Time` and clears `Notified`, so a moved todo reminds again. An older build drops both on its next
    write.
    `context todo add <yyyy-MM-dd|today|tomorrow> [HH:mm] <text>` (a time-shaped word after the date is the time; a bad
    one is the usage error `That time isn't valid. ...`), `context todo add every <weekday|day|month> <text>` and the desktop's entry row add (text at most 200 chars, past dates allowed); `context todo done <text>` picks the
    todo by its text and marks it done by its id (job 293: then appends it to the done log); the desktop marks the ticked todo done by its id.
    **No todo numbers anywhere** (command line and desktop alike): a todo is shown as date and text, picked
    by its text and marked done by its hidden id. `TodoPicker.Pick(todos, query)` (Core, used by `context
    todo done`) compares the trimmed query, ignoring case (ordinal), with each todo's one-line text
    (`TodoPicker.OneLine`: `SafeText.Clean`, line breaks as spaces) in `List()` order and returns a `TodoPick`: the
    first todo whose text equals the query, else the only one containing it, else no todo and the count of todos
    containing it (0, or 2 and more); a digit is text like any other. `todo done` checks in this order: no text (a
    usage error, `todos.json` not read), an empty list (`There are no todos to mark done.`), `No todo
    matches "<query>".`, `<n> todos match "<query>". Type more of the todo's text.` (query cleaned;
    nothing removed), then `Complete(item)` with the listed todo: `Done: <text>`, or `The todo list changed. Nothing
    was done.` (exit 1) when the todo went away or its text or due date changed in between (the internal test hook
    `Cli.BeforeTodoDone` runs right before that call). Job 201: it picks over the merged list (`PickEntry`; a bad
    `context.db` is `Can't read context.db.`, exit 1, before any pick); a picked note todo goes through
    `NoteTodos.Complete` (`Done: <text>`, else the `NoteTodos` texts on stderr, exit 1).
    `today` is injected as `Func<DateOnly>` (and `TodoStore` takes an optional UTC clock), so tests never
    use the real clock.
  - **Move markers** (job 599, `TodoMoveMarker.cs`, `TodoMove.cs`): an open local checkbox (`- LATER text` or `- NOW text`
    since job 602, any list marker, outside fences, never a topic: `NoteTodoParser.ParseCheckboxes`) whose raw text
    after the keyword ends with
    `[=>T]` moves when its plain note saves (desktop only, see [desktop-editing.md](desktop-editing.md)).
    `TodoMoveMarker.TryParse(text)` reads the raw text after the box (before `due:` is taken or spaces collapsed, so
    the Logseq boxes of #588 can reuse it): the last `[=>` ... `]` span, preceded by whitespace and followed only by
    spaces (a trailing `\r` ignored); `T` trimmed is 1 to `MaxNameLength` (200) chars without `[`, `]` or a control
    char, may hold spaces and is not inside a code span. `@next` (any case) is `CurrentMeeting`, `<name>@next`
    `NamedMeeting` (name without the suffix), anything else `Page`; any text after the marker (`[=>A] due:...`)
    means no marker. `Unmarked(line)` gives a list line without its marker (any one-char box or Logseq keyword). `TodoMove.Find(text)` gives at
    most `MaxMoves` (20) `TodoMoveLine(Index, Raw, Moved, Target)` in line order, each with text before the marker;
    `Moved` is `- LATER <text>` or `- NOW <text>` (the keyword kept, marker removed, text trimmed). `Without(text, indexes)` drops lines with their own line
    end; `Appended(text, line)` adds a missing final newline first.
    Each line also has `Children` (job 685): the lines of its block, outdented, `\r` dropped, blank lines as empty
    strings. The block (`NoteTodoParser.BlockLength(lines, at)`, the same end rule as job 675's `Children`) is the
    lines after the todo up to (not including) the first non-blank line whose indent width (tab = 4, space = 1) is
    not greater than the todo's, a fence line (```` ``` ```` after optional spaces or tabs), or the end; trailing
    blank lines are not part of it. `NoteTodoParser.Outdented(line, prefix)` removes the todo line's leading
    whitespace from a block line that starts with it and leaves any other line as written. `Indexes` is the todo's
    line and its block's (for `Without`); `Appended(text, line, children)` adds the children after the line. A
    marked todo inside the block of one `Find` already returned is skipped (nested markers: it travels inside its
    parent's block, marker as written); under an unmarked parent it is found with its own block. A block of more
    than `MaxChildLines` (200) lines is refused (`TooManyLinesText`). Names resolve only against `NoteStore.List()`
    (`FindPage`: exact, then ignoring case) and calendar titles, never as paths. Meetings: `TryOccurrence(name)`
    reads `Meetings/<part>/yyyy-MM-dd` (folder any case, a real date), `MeetingPart(name)` strips a leading
    `Meetings/` (empty for another `/`), and `Next(list, calendar, feedFor, part, from)` is the earliest instance
    from `from` for `WindowDays` (35): occurrence notes of the part (ignoring case) and the appointments whose
    `MeetingNote.TitlePartFor` equals the part ignoring case and that start on the day (`CalendarStore.Day` with the
    feed's events of that day, day by day up to the first note's date); a note on its date wins. `CarryFilter(moved)`
    is `MeetingNote.Ensure`'s `keepCarried` (passed on to its `CarryOver(..., keep)`): a carried line is
    left out when, unmarked and as `- LATER|NOW <text>`, it is a moved line, so a todo moved into an early note is there
    once. Fixed texts and `StatusText(edits, out red)` live in `TodoMove`.
  - **Custom themes** (job 579, `ThemeStore.cs`, colours in `ThemeColours.cs`, desktop only): each theme is
    `<root>/themes/<slug>.json` (a slug is runs of `a-z0-9` joined by single `-`, at most 40 characters, made from the
    name by `SlugOf`; a taken slug gets `-2`, `-3`, … with the stem cut so the whole stays within 40), holding
    `{"name":"…","base":"system"|"light"|"dark"|"cream","colours":{…},"cardColours":{…}}`. `colours` (and, for a Cream
    base only, `cardColours`) hold only the keys that differ from the base's built-in values
    (`ThemeColours.Keys`: `background`, `panel`, `frame`, `text`, `sidebar-text`, `todo-text`, `grey`, `line`,
    `accent`, `accent-strong`, `on-accent`, `selected-row`, `tag-bg`, `tag-text`, `red`, `yellow`; each `#rrggbb`,
    lower-case; `ThemeColours.BuiltIn` mirrors `app.css`, checked by `DesktopSourceTests`). Job 583: `sidebar-text`
    and `todo-text` are derived keys: without a value they follow the same set's `text` (`Merged` gives them its
    merged `text`, `Differing` drops one equal to it), so a file written before job 583 reads as before. Writes go through `PrivateFile` (folder 0700, file 0600 on Unix) as a
    temp file `.<slug>.json.<guid>.tmp` moved into place; a file over 16 KiB is never written. `Read(slug)` never
    throws: a bad slug, a missing file, one over 16 KiB, broken JSON, duplicate properties, a non-object or a name
    that is empty once cleaned to one line give null; an unknown base reads as System and unknown keys or bad values
    are dropped. `List()` lists only `<slug>.json` files (at most 1000 entries looked at; dot files and temp files
    are no slugs), sorted by name (ignoring case, then ordinal, then slug), at most 50. `settings.json` stores the choice as
    `"appearance":{"theme":"custom:<slug>"}` (`ThemeChoice.Parse`; `ReadTheme()` still gives `System` for it); a
    chosen theme whose file is gone resolves to System and the setting stays.
  - **Preset themes** (job 580, `ThemePresets.cs`): theme files in the same format shipped with the app as embedded
    resources of `Context.Core` (`src/Context.Core/Themes/<slug>.json`, resource `Context.Themes.<slug>.json`), read
    by the same checked parser (`ThemeStore.Parse`) and never from disk. The only one is Dim Cream (`dim-cream`, base
    Cream, no frame overrides, dimmer warm cards: background `#eee9df`, panel `#e6e0d4`, accent `#9f362d`, yellow
    `#7a5600` (job 583); every
    contrast pair and the focus ring on its cards at least 4.5:1, `ThemePresetsTests`). It is chosen as
    `"appearance":{"theme":"preset:<slug>"}` (`ThemeChoice.Preset`; no clash with `custom:<slug>`); a preset value
    the app doesn't ship resolves to System. Presets are read-only: New theme… copies one into `themes/`.
  - **Outline notes** (job 584, `OutlineNotes.cs`): `OutlineNotesStore` keeps `<root>/outline-notes.json`,
    `{"outline":["<full name>", …]}` (distinct names, each `RecentNotes.IsValidName`; order carries no meaning), the
    notes the desktop editor opens in outline mode. It holds names only, never note text, and the flag is never
    written into a note. Read through `BoundedFile` (1 MiB, `NameListFile.Read`); written through `PrivateFile` (0600,
    temp file + move, `NameListFile.Write`). Unlike `pinned.json` a broken, foreign-shaped or oversized file reads as
    empty (every note opens as prose) and is never overwritten: `Write` throws an `IOException` and leaves its bytes
    (`NameListFile.TryRead` is null for such a file, `[]` for a missing one). Pure steps `OutlineNotes.Add`, `Remove`,
    `Renamed` (the note and its `name/…` subpages), `Removed` (the same, dropped) and `IsBodyEmpty(text, name)` (only
    blank lines after a `# <name, last part or shown title>` title line); `Change(step)` writes only when the list
    changes. `DailyNote.Ensure` adds a daily note it creates (best effort: a failed write still returns `Created`); the
    desktop adds New note, New subpage and link-created notes, carries the flag on rename and move and drops it on
    delete, merge and seal (`DesktopActions`), never for a sensitive note.
  - **Collapsed bullets** (job 587, `CollapsedBullets.cs`): `CollapsedBulletsStore` keeps
    `<root>/collapsed-bullets.json`, `{"notes":{"<full name>":["0.1", …]}}` (names ordinal, each
    `RecentNotes.IsValidName`; per note at most 1000 distinct paths, each 1-64 chars of ASCII digits and dots with no
    empty part, `CollapsedBullets.IsValidPath`), the bullet items the desktop editor opens collapsed. It holds names
    and index paths only, never note text, and never changes a note's file. Read through `BoundedFile` (1 MiB);
    written through `PrivateFile` (0600, temp file + move). As `outline-notes.json`, a broken, foreign-shaped or
    oversized file reads as empty (every note opens expanded) and is never overwritten: `Set` throws an `IOException`
    and leaves its bytes; `Renamed` and `Removed` refuse it the same way. `Set(name, paths, existing)` first drops
    every entry whose name is not in `existing` (the full names of the notes that exist; the note's own entry is
    always kept or set) and writes only when that or the note's sorted list changes the entries (an empty list
    removes its entry). The desktop loads it once into `DesktopState` (`CollapsedOf`) and stores the editor's
    `OnCollapsed` reports through `DesktopActions.SetCollapsed` (outside the busy gate, like `RecordOpened`; refused
    for a sensitive or missing note; `existing` is the names of `notes.List()`). Entries follow their notes (job
    926): a rename or move carries the note's entry and its subpages' entries (`Renamed(oldName, newName)`), a
    delete (plain or sensitive) or merge drops them for the deleted or merged-away note (`Removed(name)`), each
    written only when the entries change, and `CollapsedOf` is then set to what the file holds. A stale path is
    ignored. No count of notes is capped. A file that is already over 1 MiB or broken is left as it is and refused,
    as before (collapse state is then not saved; deleting the file starts it again).
