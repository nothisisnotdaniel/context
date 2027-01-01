# Desktop editor bundle

Read this before you change the editor bundle in `src/Context.Desktop/editor/`: code in notes, code blocks, the theme and the Jint test hooks.

## Code in notes, theme and test hooks

Code in notes (job 283): `toggleInlineCode` (`Mod-e`, also `Mod-`` `) and
`toggleCodeBlock` (`Mod-Alt-c`; touched paragraphs and headings become one block, a block becomes one paragraph per
line) in `view.js`; typed (job 290): `` `text` `` becomes inline code on the closing backtick (`inlineCodeRule`: no
empty span, none after a backtick or backslash, none over a chip or code text; the next character is plain), and
``` ``text`` ``` on the second closing backtick (job 1075, `doubleInlineCodeRule`), so the code can hold a backtick:
one space inside each fence goes when both are there and the text is not only spaces; none for an empty span, a run of
three or more backticks, an opening run after a backslash, or over a chip, line break or code text. While such a span is
open (`openDoubleRun` pairs the runs of exactly two backticks from the block's start to the caret), `` `text` `` stays
text, also after a stray double run (``` Use `` and `x` ``` shows `x` as code only after reopening). Typed too:
```` ```lang ```` + Space at a line start or Enter on a paragraph that is only ```` ```lang ```` (`enterFence`) makes a
code block with that `params`. On save `markdown.js` writes `node.text` as is, but for the backslash before a lone
backtick (see "Lone backticks before code"; the parser
keeps `\*` and `&amp;` as their source characters through `keep_escapes`, so they show raw and round-trip). The two toggles are also run by the `div.format-bar` toolbar (`EditorInterop.ToggleInlineCodeAsync` /
`ToggleCodeBlockAsync`, shown only while mounted and not locked). Enter in a code block is a newline (also in a list
item); Tab in a code block (job 447, `indentCode`/`outdentCode` before the list bindings, also inside a list item) adds two spaces at the caret or at the start of each touched line and Shift-Tab removes up to two spaces or one tab; Esc there lets the next Tab or Shift-Tab move focus on (`escapePlugin`; test hook `keySequenceMarkdown`).; the block input rules carry `inCodeMark = false`. `src/highlight.js` (DOM-free; `lowlight` 3.3.0 MIT and
`highlight.js` 11.11.2 BSD-3, only the 11 languages of its `Languages` table, no auto-detection) gives `tokens(text,
lang)`, drawn as class decorations by the `codeHighlight` plugin for the blocks `changedCodeBlocks` names (over
20,000 chars stay plain). `changedCodeBlocks(oldDoc, newDoc)` scans from both ends (job 969): the code blocks at
the start and at the end that are the same node object before and after the transaction are skipped (the two runs
never overlap), and only the new-doc blocks between them are re-tokenized, so inserting or deleting a block early in
a note no longer re-colours every later block; a moved or pasted copy of a block counts as changed.
Long code lines wrap at the block's edge (job 438: `pre-wrap` +
`overflow-wrap: anywhere`, also in `NoteHtml`; display only, text, Markdown and Copy unchanged). The non-Mermaid code-block view has a header with `select.code-language` (replaces the first
params word, one undo step) and `button.code-copy` (`copyText`: clipboard, else `execCommand("copy")`). Colours are
the `--code-*` variables in the theme blocks of `app.css`. Theme (job 341, `src/theme.js`): `setTheme(name)` sets
`data-theme` on `document.documentElement` for `light`/`dark`/`cream` and removes it otherwise; `app.css` has
`:root[data-theme="light"]` (`color-scheme: light`, the first `:root {` block's light variables),
`:root[data-theme="dark"]` (`color-scheme: dark` and the same dark variables as the media block, kept equal by
`DesktopSourceTests`), `@media (prefers-color-scheme: dark) { :root:not([data-theme="light"]) {…} }` and, after it,
Cream's two blocks (job 575): `:root[data-theme="cream"]` (the dark frame: `color-scheme: dark`, every variable of the
first `:root {` block, so no OS-dark value leaks in) and
`:root[data-theme="cream"] .current-region, … .todos-region, … .dialog` (the light cards: `color-scheme: light`, the
same variables again); at the end of the file `:root[data-theme="cream"] .layout.right-collapsed > .todos-region,
… .top-bar` takes the frame values back. Both the card block and this bar block also set `color: var(--text)`
(job 581), so text without its own colour rule follows the region it is drawn in, not body's frame text. Job 583:
every colour block (`:root`, the media block, dark, Cream's frame, card and bar blocks) sets `--sidebar-text` and
`--todo-text` to `var(--text)`, resolved in that block; `.layout:not(.right-collapsed) > .todos-region` (after the
card block, same weight) draws the expanded right sidebar in `--sidebar-text` and `.todo .text` uses
`--todo-text`, so a theme that sets neither looks as before. Every colour
block (not `:root[data-theme="light"]`) also sets `--frame` (the frame the cards float on), `--selected-row`,
`--tag-bg` and `--tag-text` (job 577). The shapes are the same in every theme (job 577, unscoped rules): `body`,
`.layout` and `.notes-region` on `--frame`, the layout 8px in from the top and right;
`.current-region, .todos-region` are cards (`--background`, 15px radius, 8px bottom gap), a collapsed right rail
stays flat on the frame; pill `button, .tag-button` and `:root .chip.tag` (on
`--tag-bg`/`--tag-text`); round icon buttons and sidebar toggles; a round `.todo input.done` (a grey ring, filled
with `--accent-strong` and showing a tick in `--on-accent` while checked, the checkbox focus ring kept); a bold
`h1` with tight letter spacing; the selected note row filled with `--selected-row`, rounded, without the accent
bar. `DesktopSourceTests` checks every variable, the 4.5:1 contrasts (3:1 for the focus ring on `--frame` and
`--background`) and that no theme-scoped rule sets a shape, size or weight; no other `.css` under `wwwroot/` (but
`commandbar/`, which follows the OS) or `editor/src/` queries `prefers-color-scheme`, and text fields use
`color-scheme: inherit`. Each Mermaid render message carries `theme` (`currentMermaidTheme()`:
`mermaidTheme(dataTheme, prefersDark)`, a pure test hook: `dark` for `data-theme="dark"`, or no `data-theme` and a
dark system, else `default`, so `cream`, whose diagrams sit on its light cards, too); the frame re-initializes
Mermaid per render with it, anything but `dark` counting as `default`. Job 912: each block remembers the theme of
its last request; `ContextEditor.setTheme` (after applying the theme) and a `change` of
`matchMedia("(prefers-color-scheme: dark)")` (one listener, added when the frame is made) call `redrawDiagrams()`,
which sends a new request for each live block whose text passes `shouldRender` and whose theme differs from
`currentMermaidTheme()` (a block with a request in flight is redrawn when that reply comes back with an old theme). A
redraw keeps the old picture and the `drawn` class until the new SVG arrives (no `Drawing diagram…` hint), and the
swap keeps the `.current-region` scroll top. Light and cream both draw with `default`, so a switch between them sends
nothing. Job 934: once `data-theme` and a custom theme's adopted sheet are applied (before that redraw), every
`setTheme(name, overrides)` call, also one that changes only the overrides, dispatches
`new CustomEvent("context-theme", { detail: { name } })` on `document`, with `name` as passed and no overrides; a host
without `document.dispatchEvent` or `CustomEvent` gets no event and nothing throws. The Windows title bar script
listens for it (docs/desktop-pages.md). Test hooks: `svgDataUrl` and `mermaidViewTest(node, view, getPos)` (`MermaidViewBundleTests`).
Jint test hooks: `commandMarkdown(markdown, key[, typed[, before]])` (`before` is typed first; the key runs
`editorKeys`, then `baseKeymap`) and `typedAtMarkdown` (`⟦ ⟧` mark the selection, a lone `⟦` the caret),
`changedCodeBlocksJson`, `changedCodeBlocksSpliceJson(markdown, index, deleteCount, insert)` (one transaction
replaces `deleteCount` top-level children from `index` with those of `insert`), `tokensJson`,
`languageOptionsJson`, `withLanguage`; `EditorBundle.Settled` waits for a
promise.

Linkify is off in every markdown-it instance, but markdown-it's constructor still runs `new LinkifyIt()`, which used
to build regexes of 13 to 19 KB while the bundle loaded: about 400 ms of a 1.9 s Jint load, and under heavy load a
`RegexMatchTimeoutException` in the `EditorBundle` fixture. Since job 689, `build.mjs` aliases `linkify-it` to
`src/linkify-off.js`, a stand-in whose methods find no link, so the load builds 5 small regexes instead of 27. Keep
the alias while linkify stays off; turning linkify on needs the real package back.

Tab and chips (job 644): outside a code block, and unless Esc was pressed there, Tab and Shift-Tab are always
handled (`tabCommand`), so focus never leaves the editor or jumps to a chip. Tab sinks a list item; Shift-Tab lifts a
nested one (`liftNestedItem`; on a top-level item it does nothing, where it used to turn the item into a paragraph);
where nothing can move (the first item, a top-level item, a plain paragraph) the text stays. Chips are no tab stops
(`chipDom`: `tabindex="-1"`); Enter with a chip node-selected opens it (`chipEnter`, the first of `pageKeymaps`, in
front of the outline keys; test hooks `chipKeyJson`, `clickedChipJson`). A held Enter's auto-repeats open
nothing (job 937): on a focused chip `opensChip` is false for `event.repeat`, and on a node-selected chip `chipEnter`
still handles the key but opens nothing while `editor.lastRepeat` (set by every keydown) is true; `chipKeyJson`'s
optional fifth argument `repeat` stands in for it.

## Casing and code spans in tags, links and mentions

Job 943: `markdown.js`'s `lowerInvariant(text)` (also on `ContextEditor` for the Jint tests) lower-cases the way C#'s
`ToLowerInvariant` does: each code point on its own, `String.fromCodePoint(cp).toLowerCase()` when that gives exactly
one code point, else the code point unchanged (so U+0130 stays U+0130, and U+10400 gives U+10428). `normalizeBracket`,
`tagRule`, the typed-tag input rule in `view.js` and `inlineNodes`' link and mention dedupe use it, so the editor keeps
the same tag and the same spelling of a person as the index. `EditorBundleTests` checks it against
`char.ToLowerInvariant` for every BMP code point; a web view with newer Unicode data than .NET (Node's ICU differs at
U+A7DD, U+A7E2, U+AB6C, U+AB6D) can still differ for those few letters.

`codeSpans(line)` mirrors Core's `CodeSpans`: the start of every backtick run that has a later run of the same length
on the line (an unmatched run is plain text). `noteLinkRule`, `mentionRule` and the `#[..]` branch of `tagRule` find
the current line of `state.src` and give no chip when such a run starts inside the brackets, as `NoteLinkParser`,
`PersonParser` and `TagParser` do: ``[[a `b]] c` ``, ``@[a `b] c` `` and ``#[a `b] c` `` are code, while
``[[a `b]]`` and ``@[a `b]`` alone keep the backtick in the target or name. Fences need no editor code: markdown-it's
CommonMark fences already skip `~~~` blocks and close only on a run at least as long, as Core does since job 943;
`decisions.js`'s `linesOutsideFences` (the mirror of `TagParser.IndexedLinesOutsideFences` for references and the
folder line) follows the same rule. The fixture `RoundTrip/lossless/code-in-inline.md` holds these cases for `InlineNodes_MatchCoreParsers`.

**Escaped note links** (job 957): inside `[[...]]`, `\[`, `\]` and `\\` are escapes and every other backslash is
literal, as in Core's `NoteLinkParser` (docs/tags.md). `noteLinkRule` skips an escape while it looks for the closing
`]]`, keeps `raw` as written (so the note is written back byte for byte) and stores the decoded target
(`unescapeNoteLink`): `[[Plan \[draft\]]]` is one `noteLink` to `Plan [draft]`, `[[a\b]]` targets `a\b`, and
`[[Plan [draft]]]` and `[[a\]]` are no link. `escapeNoteLinkName` mirrors `NoteLinkText.Escape`; the typed-link input
rule in `view.js` uses the same escapes. A click passes `raw` and whether Cmd (Ctrl outside
macOS) was held (`opensOther`, [split-view.md](split-view.md)) to `OnLink`, which parses it with
`NoteLinkParser.Parse`, so it opens `Plan [draft]`. The briefing's To review list, a meeting's topic `(from ...)` and carry-over `From ...:`
write names with brackets this way (`NoteLinkText.Format`). Test hook: `noteLinkTargetsJson(markdown)` gives
`{ links: [{ raw, target }], lossless }`.

**Note link picker** (job 957, `notelinkpicker.js`, plugin `noteLinkPicker` in `view.js`): typing `[[` in body text
(not after `#` or `@`, not in code) opens a listbox (`decision-picker` styling, label `Notes`) while the query after it
is at most 103 chars with no bracket, newline or inline node. It asks .NET `NoteLinkPicks(query)` (`EditorInterop`:
`[]` without a source, for a query over 103 chars or on any failure; at most `DesktopState.MaxNoteLinkPicks` (20)
one-line names). `DesktopState.NoteLinkPicks` lists the plain notes whose name contains the trimmed query ignoring
case, in ordinal order, and never a sensitive note's name; a sensitive note's editor sets no source. Arrows move,
Enter or Tab picks, Escape closes it until the cursor leaves that `[[`; with no match the row `No matching notes.`
shows. A pick replaces the typed `[[<query>` with a `noteLink` whose `raw` is `[[` + `escapeNoteLinkName(name)` +
`]]`, so `Plan [draft]` inserts `[[Plan \[draft\]]]`. Test hook: `noteLinkPickJson(text, pos, name)`.

## Outline notes

Outline notes (job 584): `mount(element, markdown, dotnet, images, name, outline)` opens a note in outline mode when
`outline` is true (`NoteEditor` passes `State.IsOutline(name)`, never for a sensitive note) and `isOutlineBody(markdown,
name)` (`markdown.js`) holds: the body after the hidden title and the attribute block is empty or exactly one bullet
list that round-trips losslessly. Any other body opens as prose; nothing is written and the flag stays. An empty
body opens as one empty bullet with the caret in it (`emptyOutline`) and saves back as the empty body
(`serializeOutline`), so opening and leaving it changes nothing; the body gets class `outline-note`. In outline mode
`outlinePlugin` (an `appendTransaction` that wraps any top-level block into the list) and `keymap(outlineKeys())` run
in front of `editorKeys`: Enter at the end of a bullet without sub-bullets makes an empty sibling (with sub-bullets or
a heading: see Enter in bullets below), in the middle splits it (after a task with
text the sibling or second half is a plain bullet; Alt-Enter makes it an unchecked task of the same kind, and a done
task's second half stays done, job 727; elsewhere Alt-Enter is Enter); Enter on an empty
last indented bullet outdents it, on an empty top-level bullet it is handled and changes nothing (the list never ends);
Shift-Enter is a hard break in the bullet; Tab / Shift-Tab sink / lift the bullet with its children (no previous
sibling or top level: handled, no change; inside a code block the job 447 code indent runs first); Backspace at a
bullet's start (`outlineBackspace`, job 1072) first makes a task bullet of any kind a plain one (its text, children,
level and collapsed state stay); on a plain bullet it joins the text to the bullet above (children stay), and at the
note's first bullet it removes the bullet when it is empty, has no children and a bullet follows (the caret goes to
that bullet's start), else it is handled and changes nothing; each of these changes is one undo step; Alt-ArrowUp /
Alt-ArrowDown swap the bullet with its children with its sibling (one undo step; none at the edges). Pasting plain
text with two or more non-empty lines (`outlinePaste`, after smart paste's table and link handling) inserts one
sibling bullet per line at the caret's level (a leading `- `, `* ` or `+ ` is dropped, blank lines too). The block
input rules don't wrap a bullet's first paragraph in another list (`notFirstInItem`), so typed `- ` and `1. ` stay
text (`# `, fences, `[ ] ` and `LATER ` act inside the bullet; `> ` quotes it, see Styling in lists); `list_item` content is `block+` (`schema.js`), so `- ## Heading` and a fenced block under a bullet
parse and save indented two spaces. Prose notes keep every key as before (Alt-ArrowUp is not bound there). The More
actions item `outline-note` (`Outline note`, `menuitemcheckbox`) shows checked on an outline note and, on a prose
note, unchecked only while its body is empty; choosing it saves unsaved text first, calls
`Actions.SetOutline(name, bool)` and remounts. Jint test hooks: `isOutlineBody`, `outlineKeySequenceMarkdown(markdown,
keys)` (as `keySequenceMarkdown`, outline keymap first; a `type:<text>` key types through the input rules),
`outlinePastedMarkdown(markdown, text)` (null when the usual paste runs) and `openedJson(markdown, name, outline)`
(`{outline, markdown, bullets, caretInBullet, dirty}`).

## Enter in bullets

Enter and Alt-Enter in a bullet that has sub-bullets or a heading (job 1106, `view.js` `bulletEnter`) work the same in
outline and ordinary notes; the outline keys and `editorKeys` both run it before their own handling:

- At the end of an expanded bullet with sub-bullets, an empty one too, the new empty bullet becomes its first
  sub-bullet, with the caret in it; the existing sub-bullets stay below it. This holds at the end of any paragraph or
  heading above the sub-bullets, so from a bullet's first line the caret moves past a further paragraph or a code block
  of that bullet. On a collapsed bullet the new one follows on the same level (see Collapsed bullets).
- Enter never copies a heading to another bullet. In front of a heading the new empty bullet goes above, and the heading
  bullet keeps its heading, task state, sub-bullets and collapsed state (the caret stays in front of the heading). In
  the middle the first part keeps the heading and the second part, which takes the sub-bullets, is a paragraph
  (`plainSecondHalf` in `splitItemCommand`). A heading further down in its bullet is different: Enter in front of it
  starts the new bullet at the heading itself, which takes what follows it, and the blocks above stay in the old one.
- On an empty sub-bullet with more bullets below it on its level the key is handled and changes nothing, because moving
  it out would take the ones below along. An empty last sub-bullet still moves one level out.
- The new bullet is plain on Enter. Alt-Enter uses the same places and makes an unchecked task of the same kind when the
  bullet is a task (`siblingAttrs`).

Every other bullet, and a heading outside a list, keeps its Enter: an empty top-level bullet ends the list in an ordinary
note and stays in an outline. Each Enter is one undo step.

## Styling in lists

Styling in lists (job 594, `view.js` `markRules`): bold and italic are typed the same way in a paragraph, a heading
and a bullet item (top level or nested, prose and outline mode). On the closing delimiter `**text**` / `__text__`
becomes `strong` and `*text*` / `_text_` becomes `em`: the delimiters go, other marks on the text stay and the next
typed character carries no such mark; the note saves as `**text**` / `*text*`. The text holds no delimiter character
of its kind, no chip or line break, neither starts nor ends with whitespace and doesn't end with a backslash; the
opening delimiter follows no backslash and no delimiter character of its kind, and `_`/`__` follow no letter or digit,
so `snake_case_name`, `2 * 3 * 4` and `\*a*` stay text. The strong rules run before the em rules, so the second `*` of
a closing `**` never makes em. Never in a code block or over inline code (`inCodeMark = false`). `undoInputRule` is
not bound: Mod-z undoes the conversion with the typing history groups with it. `> ` at the start of a bullet item's first paragraph wraps that
paragraph in a blockquote inside the item (saved `- > text`, still an outline body); `- ` and `1. ` there stay text.
Jint test hook: `typedAtJson(markdown, text[, outline])` (as `typedAtMarkdown`, returns the doc JSON as `docJson`
gives it; `outline` true runs the outline rules and plugin).

## Collapsed bullets

Collapsed bullets (job 587, `view.js` `collapsePlugin`): a `list_item` of a bullet list whose content holds a nested
list has sub-items and can be collapsed (ordered list items can't). The plugin state is a sorted set of collapsed item
positions, mapped through every transaction (an item that is deleted, or loses its last sub-item, drops out) and drawn
as node decorations (empty attrs; spec `{bulletParent, collapsed}`) that `listItemView(node, view, getPos,
decorations)` reads: the `li` gets `has-children` and `collapsed`, and a parent draws `span.bullet-toggle` first
(`contentEditable=false`, `role=button`, `aria-expanded`, `aria-label` `Collapse`/`Expand`, title `Collapse (Cmd+Up)`
or `Expand (Cmd+Down)`, Ctrl off macOS); a mousedown on it toggles the item. `Mod-ArrowUp` / `Mod-ArrowDown`
(`editorKeys`, so in prose and outline notes) collapse / expand the innermost item holding the caret; in an item
without sub-items, or one already in that state, the key is handled and changes nothing (so inside a list they
replace the macOS Cmd+Up/Down jump to the document's start/end); outside a list it is not handled. A toggle is a meta transaction with `addToHistory: false` and no doc change, so the note stays clean and it
is no undo step; collapsing with the selection in the item's sub-items moves the caret to the end of its first
paragraph. Enter at the end of a collapsed item's first paragraph (`collapsedEnter`, before `splitItemCommand`)
inserts the new empty sibling after the item, which stays collapsed: a plain item after a task with text, an unchecked
task of the same kind on Alt-Enter or after an empty first paragraph (job 727). The toggle (job 606) is as tall as a text line
(`height`/`line-height` 1.25em of the 1.2em toggle font, which is 1.5em of the base), 22px wide with a 1.2em
arrow, left of the bullet. `editor.css`: a parent that isn't collapsed draws a 1px
thread line in `var(--line)` from under its bullet (`li.has-children:not(.collapsed)::after`); a collapsed item hides
its nested lists and always shows its toggle (pointing right); no theme-scoped rule. `mount(…, outline, collapsed)`
takes the stored paths (child indices from the doc down to the item joined by `.`, for example `0.1.1.0`; a path that
names no collapsible item is ignored) and, after every transaction that changes the list, calls `OnCollapsed(json)`
once with the sorted JSON array. Jint test hooks: `collapseJson(markdown, collapsed, keys, outline)` (keys as
`outlineKeySequenceMarkdown`, plus `toggle:<path>`; `{handled, markdown, collapsed, parents, caret, dirty, changes,
reported}`) and `listItemViewTest`.

Job 693: the selection never ends inside hidden sub-items (`collapsePlugin`'s `appendTransaction`, `collapseAppend`,
which runs after a transaction that set the selection or changed the doc). `hiddenBy(state, pos)` is the outermost
collapsed item whose nested list strictly holds `pos`. A selection-only move that lands there skips it: a head that
moved forward goes to the first text position after the item that no collapsed item hides, else (or when there is
none) to the end of the item's first block; a hidden anchor of a `TextSelection` goes to the same place, a visible
one stays. A jump (`jumpTransaction(state, pos)`: caret, the `collapseRevealKey` meta, `scrollIntoView`; used by
`scrollToHeading`, `scrollToLine` and `scrollToDecision`) or any doc change (an edit, undo, redo) that lands there
expands every collapsed item hiding `from` or `to` instead, in one `{expand: [positions]}` meta transaction (no undo
step, the note stays clean, one `OnCollapsed`). An `AllSelection` is left alone. `collapseJson` also takes
`caret:<path>` and `caretEnd:<path>` (a selection-only move to the start / end of the textblock at path),
`extend:<path>` (keeps the anchor, head to that textblock's start) and `reveal:<path>` (through `jumpTransaction`),
each handled when its path names a textblock, and returns `hidden` (the selection's `from` or `to` is hidden).

## Escape and focus mode

Job 659: an Escape the editor uses itself stops at the editor (`event.stopPropagation()`), so the page's focus-mode
Escape (`NoteEditor.OnEscape`) never sees it: the two completion lists (`decisionPicker`, `todoMovePicker`) when one
is open and closes, and `escapePlugin` when the caret is in a code block (`escapeUsed(state, key, listOpen)`). Every
other Escape bubbles on. Jint test hook: `escapeStoppedJson(markdown, typed)` (⟦ caret, `typed` through the input
rules; `{stopped, listOpen, inCode}`, a list counting as open where the cursor ends a `#!d` text or a move marker).

## Selected text

Job 681: `selectedText(element)` returns the text of the view's selection (`doc.textBetween(from, to, " ")`, so
block breaks become spaces; a text over 1000 chars has its whitespace runs made one space, leading whitespace
dropped and is cut to 1000) while the view has the focus and the selection is not empty, else `""`; the search
shortcut (default Ctrl/Cmd+Shift+U, see docs/key-bindings.md; `NoteEditor.SelectedTextAsync` through
`EditorInterop.SelectedTextAsync`) prefills the
Search popover with it. Jint test hook: `selectedTextFor(markdown)` (the same text over the ⟦ ⟧ selection, no focus
check; a lone ⟦ gives `""`).

## Forward delete

Job 596: Del on an empty paragraph that is not inside a list item and has a block after it (`deleteEmptyLine` in
`editorKeys`, ahead of `baseKeymap`) removes only that paragraph in one undo step and puts the caret at the start of
the next block's first textblock, so a list below keeps its first bullet. Every other Del (text, a selection, the
last block, a code block, an empty paragraph in a list item, outline notes) is still `baseKeymap`'s.

A web or attachment link in a note shows the pointer cursor, and on hover turns to the text colour with a thicker
underline (`.note-editor-body .link` and `:hover` in `editor.css`, job 610).

## Bullets

Job 730 (folds in job 643): the editor draws one bullet for every item of a bullet list, plain items and TODOs alike,
in prose and outline notes. `.note-editor-body ul` has `list-style: none`, and the one rule
`.note-editor-body ul > li::before` draws a round dot in the text colour (`currentColor`), `0.4em` wide and high
(about 6px at the body size), at `left: -15px` (where the browser's disc was) and `top: calc(0.75em - 0.2em)`, the
middle of the item's first 1.5 line; `ul > li` is `position: relative`. A TODO's bullet sits in front of its toggle
and checkbox; a task item in a bullet list is not pulled left (`ul > li.task` keeps `margin-left: 0`). A global todo
(`- GLATER`) differs only in colour: `ul > li.task.global::before` sets just `background: var(--accent-strong)`, with
no second dot; its box still names the kind (`aria-label` `Todo`, a note checkbox `Checkbox`). No TODO line has a
tint or background: the checkbox marks a TODO and the accent bullet a global one.

When an item starts with a heading (`li:has(> div > h2:first-child)`, the plain content `div` and `div.task-body`
alike), its bullet has the same size and left position as every other bullet (job 1069). Only its `top` differs, which
centres it on the heading's first line: `calc(<0.75 × the heading's font size> - 0.2em)`, half of the heading's 1.5 line
less half the bullet (`h2.heading-level-1` 2em: `1.5em`, `h2` 1.6em: `1.2em`, `h3` 1.3em: `0.975em`). Such a heading has
`margin-top: 0` in the item (`li > div > h2:first-child`, the same for `h3`), so its first line starts at the item's top.
Ordered items keep their numbers (an ordered task item keeps `margin-left: -20px` and no bullet), and the smaller todo
bullets outside the editor (sidebar, All todos, person pages, board cards, `app.css` `.todo-children`) are unchanged.
The Markdown a note saves is the same. `DesktopSourceTests` (`EditorCss_OneBulletRule`,
`EditorCss_GlobalTodo_AccentBulletOnly_NoTint`, `EditorCss_HeadingItemBullet_SameSizeAndCentred`) and
`TaskBulletBundleTests` check it.

## Jump to a line

`scrollToLine(element, line)` (job 683) puts the cursor at the start of the first text block that starts on or
after the 1-based file line `line` of the saved note (title line and attribute lines counted), scrolls it into
view, focuses the editor and returns true; a line that is not a whole number above 0, or past the last block, or a
document whose blocks don't match the Markdown's block tokens (`textblockLines` in `markdown.js`) gives false and
changes nothing. `EditorInterop.ScrollToLineAsync`; the Jint hook `lineBlockText(markdown, line)` returns that
block's text (or null) for `EditorBundleTests`.

## Add a summary

`appendSummary(element, json)` (job 1096, `EditorInterop.AppendSummaryAsync`) adds the section of an AI summary at the end of
the note as one undo step of its own and returns true; JSON without a section, or an unmounted editor, gives false and
changes nothing. `json` is `{ "prose", "outline" }`, both Markdown (`AiSummary.SectionJson`, see [ai.md](ai.md)): an outline note
takes the second, one bullet that joins its list, so it stays an outline note. An empty last paragraph, or the one empty
bullet of an empty outline note, makes room for it. The Jint hook `appendedSummaryJson` (`SummaryBundleTests`) gives the
text before, after, undone and redone.

## Rewrite a selected passage

`setRewrite(element, on)` (job 1116, `EditorInterop.SetRewriteAsync`) turns the rewrite popup on or off; it is off after every
mount. While it is on, a selection of text (or select all) shows the popup below its end: a `role="toolbar"` with the buttons
Clearer, Shorter and More formal. Without room below, it stands above the selection's start; only a selection that leaves
no room on either side is covered, at the column's lower edge. It is placed again on every scroll and window resize. A
caret, a selected image or chip and blank text show none, and it goes when the focus is in neither the text nor the popup.
`Ctrl/Cmd+Alt+R` (`Mod-Alt-r`) moves the focus into it (the buttons' titles name the key, and the first one has it as
`aria-keyshortcuts`), Left and Right move between the buttons, Enter or Space picks and Esc goes back with the selection
kept; without a popup the key does nothing. A pick calls `OnRewrite(kind)`, which only raises `EditorInterop.RewritePicked`.
The popup changes no text and is not part of the note.

- `rewriteSelection(element)` gives the selection as Markdown, unsaved edits included, or `""`. Spaces at its two ends are left
  out and stay in the note. In a code block it is the literal code.
- `replaceSelection(element, passage, rewrite)` replaces it with the Markdown `rewrite` (literal in a code block) as one undo
  step, and what is typed next is a step of its own. It gives false and changes nothing when the selection is no longer
  `passage`, when text outside it would change (a list put into half a paragraph, `---` below a line), or when an outline
  note would stop being one. Inside a list a rewrite without bullets becomes one item.

The Jint hooks `rewrittenJson` and `rewritePopupTest` serve `RewriteBundleTests`. What is sent is in [ai.md](ai.md).

## Add a todo below a line

`addTodoLine(element, markdown, line, todo)` (job 1102, `EditorInterop.AddTodoLineAsync`) puts the list item `todo` (one line,
`- GLATER …` or `- LATER …`, see [ai.md](ai.md)) right below the 1-based `line` of `markdown`, as one undo step of its own, and
returns true. `markdown` must be the editor's own text as it is now; another text, a blank or missing line, or an unmounted
editor gives false and changes nothing. The same goes for an add that would change more of the text than the new line and
the blank lines around it (`onlyTodoAdded` compares both texts before anything is dispatched).

- Below a list item it is the first child. Below a paragraph or heading it is a bullet of its own, or the first item of a
  bulleted list that follows directly.
- A paragraph with more lines is split below the line. A tight list stays tight.
- Inside a table, code block, link definition or blockquote it goes below the whole block; for the title line or an attribute
  line it is the first thing in the body.
- An outline note stays an outline note while it is open. One case is not kept in the file: splitting an item with more lines
  in a tight list needs a blank line there, so that note opens as prose the next time (`isOutlineBody`).

The Jint hook `addedTodoLinesJson` (`TodoLineBundleTests`) gives the text before, after, undone and redone.

## Strikethrough

Strikethrough (job 686): `~~text~~` is the mark `strikethrough` (`schema.js`, after `strong` and before `link`; drawn
as a bare `<s>`, the browser's own line-through in the text colour, no attribute or style; `s`, `del` and `strike`
parse to it). `markdown.js` enables markdown-it's own `strikethrough` rule on the `commonmark` instance (token `s`) and
writes the mark back as `~~` (mixable, whitespace expelled), so struck text round-trips byte for byte; `~a~`,
`~~ a ~~` and `a ~~~ b` stay text. A link's source signature counts `s_open`/`s_close`, so `[~~a~~](url)` keeps its
source. Typing: a fifth `markRules()` rule makes `~~text~~` struck on the closing tilde under the same guards as bold
and italic (no whitespace at either end, no tilde, chip or line break inside, no backslash or third tilde before the
opening `~~`, never in code or a URL being typed). Ctrl/Cmd+Shift+X (`Shift-Mod-x` in `editorKeys`) toggles the mark
on the selection, or the stored mark with an empty one. A DONE task with struck text keeps its DONE look. The command
line, MCP and `NoteHtml` show the tildes as written. Tests: `StrikethroughBundleTests`.

## Reference links

Reference links and their definitions are kept as typed (job 977): a note with `[a][ref]`, `[a][]` or `[a]` and a
definition `[ref]: url "title"` saves byte for byte as written. `markdown.js` wraps markdown-it's block `reference`
rule (`definitionRule`): it still reads the definition into `env.references` (with the destination as written, never
percent-encoded or decoded, as an inline link's href), and it also pushes a `link_definition` token holding the
definition's exact source lines without their container prefix. That becomes the `link_definition` node (`schema.js`,
`text*` with no marks, drawn as `p.link-definition`), so a definition shows as plain, editable text with no link mark
and no tag, note-link or mention chips (`inCode` in `view.js` treats it like code for the chip and link input rules,
and inline code is not typed in it). The serializer writes its text as is; `tight` (no blank line after it in the
file) writes the next block straight on the next line, so a run of definitions stays one block. A title on the next
line, a duplicate label and a definition in a list item or a quote are kept too. An edited definition is saved as
edited, and its new URL is read when the note is opened again. `sourceRule` gives a reference link `raw` (its exact
source) and `ref` (the label it refers to as written), so an unchanged link is written back as `raw`; a renamed one
keeps its reference, `[New][ref]`, and `[a][]` or `[a]` becomes `[New][a]`, with no `\` added. A reference link with
no definition (`[x][nope]`, `[y][]`, `[z]`) is plain text and saved as the same text; one with empty text (`[][ref]`)
stays its source text, as an empty inline link does (job 690). Reference-style images (`![r][id]`) are still
rewritten as `![r](src)`. `textblockLines` counts a definition as a text block. Jint test hook:
`renamedLinkMarkdown(markdown, text)` (the first link's text replaced). Tests: `ReferenceLinkBundleTests`,
`RoundTrip/lossless/reference-links.md`.

## Inline code copy

Inline code copy (job 689, `view.js` `inlineCodeCopyPlugin`): every inline code span outside a code block gets one
Copy button right after its last character. A span is one maximal run of adjacent text with the `code` mark in one
textblock, whatever other marks it carries (`` `a`**`b`**`c` `` is one span `abc`); a chip or a line break ends it.
Code blocks (Mermaid too) get none. The button is a widget decoration (`side: 1`, `ignoreSelection`, `stopEvent`), a
`<button type="button">` with `contentEditable=false`, class `inline-code-copy`, `aria-label` `Copy code`, title and
label `Copy`; a mousedown on it is prevented, so the caret and selection stay. A click, or Enter or Space while it
has the focus, copies the span's current text without backticks through `copyText` (clipboard first,
`execCommand("copy")` fallback); the label turns to `Copied` or `Can't copy` and back to `Copy` on mouse leave or
blur. The button is at least `6ch` wide, so `Copied` takes the room `Copy` had and the text after it stays put.
Nothing of it is in the document: `getMarkdown()`, the dirty flag, the undo history, a copied selection of the note
and `NoteHtml` stay as they were.

Tab with a collapsed caret strictly inside a span (code-marked text on both sides; `inlineCodeTab`, a keymap in
`pageKeymaps` right after chip Enter, so in front of the outline keys and `editorKeys`) is handled, changes nothing
and moves the focus to that span's button, in prose and outline notes and in list items (the item is not sunk). At a
span's start or end, outside inline code, with a selection, and for Shift-Tab, the keys do what job 644 and job 447
say. On the button, Tab, Shift-Tab and Escape give the focus back to the editor with its selection; Escape stops at
the button, so focus mode's Escape does not run.

`editor.css`: the button has `opacity: 0` (still in the layout, so the text does not jump) and shows when the pointer
is over the span (the plugin's `mouseover` sets class `shown`) or the button (`:hover`), the caret is strictly inside
the span (class `shown`) or the button has the focus (`:focus`); theme variables only, no theme-scoped rule, and a
`:focus-visible` ring in `var(--accent-strong)`. Jint test hooks: `inlineCodeCopiesJson(markdown)` (one `{ text,
offset, side, ignoreSelection, attrs }` per span in document order, `offset` the widget's index in its textblock's
text) and `inlineCodeTabJson(markdown, key[, outline])` (`⟦` caret; `{ handled, span, markdown, docChanges,
undoDepth }`, `span` the index of the span whose button takes the focus, else null). Tests:
`InlineCodeCopyBundleTests`.

## Table preview

Table preview (job 692): a Markdown table in a note stays one paragraph of `| a | b |` lines in the document (the
parser's `table` rule stays off), but while the cursor is elsewhere it is drawn as a real table. `src/table.js`
(DOM-free) has `tableRows(text)`: the paragraph's source text (`blockText`: text as written, chips and images through
`leafText`, line breaks as `\n`) is a table when it has 2 to 501 lines, line 1 (the header) and line 2 (the delimiter
row, every cell `:?-+:?` after trimming) each hold a `|` and the same number of cells (1 to 50); cells are split on
every `|` without a backslash before it, outer pipes dropped, trimmed, `\|` shown as `|`; body rows are padded with
`""` or cut to the header's count. It returns `{ align, header, rows }` (`align` per column `left`, `center`, `right`
or null) or null. Inline marks show as their plain text, chips as their raw text.
The `tablePreview` plugin (`view.js`, in `mount`'s plugin list for prose and outline notes) keeps the table
paragraphs as its state (found again only when the document changes; top level, in a list item or a blockquote,
never in a code block) and, for each one that holds neither selection end (anchor or head strictly inside its
content), draws a node decoration `class: "table-source-hidden"` and, at the paragraph's position, a widget
(`side: -1`, `ignoreSelection`, its mouse events stopped): `div.table-preview > table > thead/tbody > tr > th/td`,
built with `createElement` and `textContent` only (a cell `<b>x</b>` shows those characters),
`contentEditable = "false"`, alignment as class `align-left`/`align-center`/`align-right`. A mousedown on it prevents
the default, puts the caret at the start of the paragraph's content (its source shows) and focuses the view.
Decorations only: the document, the saved Markdown, the dirty state and the undo history never change by it.
`editorKeys` binds the arrow keys (`tableArrow`, after the existing keys, before `baseKeymap`): ArrowDown and
ArrowRight at the end edge of the textblock right before a previewed table put the caret at the table paragraph's
start, ArrowUp and ArrowLeft at the start edge of the textblock right after one at its end (`view.endOfTextblock` in
the page, the caret at the textblock's end or start in the hooks). Anywhere else, with a selection, or where a
completion list may be open at the caret (`pickerRange`, `moveRange`), the keys are not handled. `editor.css`:
`.table-source-hidden` is `display: none`; the table has collapsed borders in `var(--line)`, padded cells, bold `th`,
the header row on `var(--selected-row)` and scrolls sideways when too wide; unscoped rules only. Share HTML, the
command line and MCP show tables as before. Jint test hooks: `tableRows`, `tablePreviewJson(markdown)` (⟦ ⟧ as in
`typedAtMarkdown`; `{ tables: [{ text, shown: "table"|"source", align, header, rows }], markdown, dirty }`),
`tableKeyJson(markdown, key)` (`{ handled, caretText, caretOffset, shown }`) and `tableWidgetTest(markdown, index)`
(the index-th widget over a fake `document`, its mousedown sent once). Tests: `TablePreviewBundleTests`.
- Right-click (job 801): the window `contextmenu` listener keeps the native menu only for an input, a text area or editable editor text; a non-editable node inside the editor (a #tag or [[note link]] chip) gets no browser menu.

## Lone backticks before code

Job 1122: a single backtick in plain text, before a code span in the same paragraph, heading or table text, would pair
with a backtick of that code when the note is read again. So `serialize` writes a backslash before it (``a \` b `x` ``)
when the next run of one backtick after it, past the pairs already made and across soft line breaks, belongs to a code
span, or when it touches a code span's fence with code after it. Nothing else is ever escaped. `loneTicks` decides this
from the runs as they will be written (`writtenRuns`), in one pass back and one forward, so it is linear.

`parse` hides exactly the backslashes that `serialize` would write again (`changeLoneTicks`), so opening and saving
changes no byte; any other `` \` `` shows as typed. A `` \` `` the user typed before code therefore shows without its
backslash after reopening. When the later code is deleted, the next save writes the backtick without the backslash.
The shared page hides the same ones (Core `AddedBackslashes`); lists that show a source line (todos, decisions, search)
show the backslash. A table is one paragraph on both sides, so backticks pair across its cells and rows.

Known limits: the editor and the shared page can differ on which backslash they hide
- after an unmatched `[`, where markdown-it can read no code and Core does (the editor then shows the backslash);
- around a fence that is indented by four, stands in a list item or has a backtick in its info string (so also a line
  that starts with a code span in three backticks), because Core has its own fence rule (see [tags.md](tags.md)).

These are the causes found in a sample of random notes; there may be more.

## Old escape cleanup

Before job 290 the editor saved backslash escapes (`\*`, `` \` ``, `\_`, `\[`, `\#` and more); since then it keeps
them as source text, so such a note shows them raw. More actions `Clean up old escapes` (job 970, id `clean-escapes`,
right after `History`, on plain and sensitive notes) removes the escapes the note doesn't need. With unsaved changes it
shows `Save <name> first.` and does nothing. Otherwise `Main.razor` passes the open note's text to the bundle's
`oldEscapeCleanupJson(markdown)` (`EditorInterop.OldEscapeCleanupAsync`), which answers `{ text, removed, lines:
[{ line, before, after }], capped }` (`line` 1-based, `before`/`after` the whole source line). A candidate is a `\`
that markdown-it reads as an escape in inline text before ASCII punctuation other than `|`; a `\` in a code span, a
code block, an autolink, a `[[note link]]`, an image's alt text or a hard break is never one. Candidates are tried in
source order, and one is removed only when the escape-reading parse (the bundle's rules without `keep_escapes`, so
`\*` reads as `*` and `&amp;` as `&`) of the text without it, and without the ones removed so far, equals that parse of
the original (`Node.eq`; a parse of only the candidate's top-level block rejects most first). So the note still looks
the same, and some escapes stay because removing them would change it: `\# Heading`, `\#tag`, `1\. not a list` and
`\- dash` at a line start, one of `\*a\*` (both gone would be emphasis), `\&amp;` (else it reads `&`). A `|` escape
stays so a table cell can't change. Entities stay byte for byte (only backslashes are ever removed). One call checks at
most `MaxEscapeChecks` (2000) candidates; the rest stay, `capped` is true and the dialog says `Some escapes were not
checked. Run Clean up old escapes again for the rest.` Nothing to remove gives the grey status `Nothing to clean up in
<name>.`; a failing or malformed answer (`EscapeCleanup.TryParse`) the red `Can't check this note for old escapes.`.
Else a `ConfirmDialog` lists up to 50 changed lines (the number grey, `-` before red, `+` after accent, the
`.diff-lines` list of the History diff, but without its wrapping and word marks), then `and <k> more lines`. Confirm
runs `DesktopActions.CleanOldEscapes`, which refuses when the note changed since the preview or when
`OldEscapes.IsEscapeRemoval` (Core) finds the cleaned text changes more than escape backslashes, and otherwise saves
through the normal save: the old text becomes a History version, CRLF and BOM stay, and the editor shows `Cleaned up <n>
escapes in <name>.`. Jint test hooks: `escapesReadDocJson(markdown)` (the escape-reading parse as JSON) and
`oldEscapeCleanupMax`. Tests: `OldEscapeBundleTests`, `OldEscapesTests`, `CleanOldEscapesActionsTests`,
`MainTests.CleanEscapes_*`.

## Work item hover

Job 1012 (#790): while the Azure DevOps setting is on (see Azure DevOps status in
[desktop-features.md](desktop-features.md)), hovering a work item reference in a note shows the item's Azure DevOps
title, state and assignee as the reference's native tooltip. `workitems.js` (DOM-free) finds the references by
`WorkItemParser`'s rule: `#` or `AB#` (AB in any case) at the start of a text block or after whitespace, then 1 to 9
digits with the first 1-9, not followed by a letter, a digit, `-`, `_` or `#`. The view's `workItemPlugin` scans each
text block outside code blocks with code-marked runs and non-text nodes (tag, link and mention chips) as U+FFFC and a
hard break as a line break, and draws each reference as `Decoration.inline` `span.work-item` with `data-item="<n>"`
(a dotted underline in the text's colour, `cursor: help`). A `mouseover` that enters a span calls
`OnWorkItemHover(n)` once (not again while the pointer stays on the same reference); `EditorInterop.OnWorkItemHover`
raises `WorkItemHovered` only for 1 to 999999999.
`NoteEditor` sends `setWorkItemHover(DesktopState.DevOpsOn())` after every mount, save, remount and restore (a new
editor starts with it off). On a hover it awaits `DesktopState.DevOpsStatus(item, token)` (the item page's lookup,
its 5-minute cache, shared request, 5 s timeout and key store; its own `CancellationTokenSource`, cancelled on
dispose; tests wait on `LastWorkItemHover`) and sends `setWorkItemTip(n, text, failed)` with
`DesktopText.DevOpsHoverTip`: `#<n> <Title> — <State> — <Assignee>` (each through `OneLine`, `Unassigned` when
none; `AB#1234`'s tip starts `#1234 ` too) or a failure's fixed line from `DevOpsFailureText` with `failed`, which
adds class `grey` (the reference reads grey, the reason is in the tooltip). With the setting turned off since the mount
the hover sends `setWorkItemHover(false)` and no tip; with it off nothing is read or sent. Off drops every span and
tip; the tip is set only as the `title` attribute (at most 2000 chars; .NET cuts a longer line with an ellipsis),
never as markup. Both calls are meta
transactions out of the undo history: no text, dirty state or undo step changes, and the same tip again draws
nothing. Sensitive notes get the hover too: only the item number leaves the machine. The tip is fetched on the first
hover, so on a cold cache the browser shows it when the pointer next rests on the reference. Jint test hooks:
`workItemDecorationsJson(markdown, tipsJson)` (hover on, tips `[[n, text, failed], ...]`; `[{ from, to, text, item,
title, grey }]`) and `workItemMetaJson(markdown, tipsJson)` (`{ spans, sameDoc, undoBefore, undoAfter, spansOff }`).
Tests: `EditorWorkItemBundleTests`, `NoteEditorWorkItemTests`.
