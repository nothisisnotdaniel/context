// The editor in the page: one ProseMirror view per host element. DOM is built only through ProseMirror's
// renderer and document.createElement; tag, link, mention and attachment PDF clicks (and Enter on a focused chip) and
// dropped files are reported to .NET, which decides what to open or store. A pasted lone link is reported too (job 244):
// it goes in as the placeholder [](<url>) (job 690), and .NET may answer with its page title through setLinkTitle.
import { EditorState, Selection, TextSelection, NodeSelection, AllSelection, Plugin, PluginKey } from "prosemirror-state";
import { EditorView, Decoration, DecorationSet } from "prosemirror-view";
import { Fragment, Slice, NodeRange } from "prosemirror-model";
import { keymap } from "prosemirror-keymap";
import { history, undo, redo, closeHistory, undoDepth } from "prosemirror-history";
import { baseKeymap, toggleMark, setBlockType, chainCommands, newlineInCode } from "prosemirror-commands";
import { splitListItem, liftListItem, sinkListItem } from "prosemirror-schema-list";
import { inputRules, wrappingInputRule, textblockTypeInputRule, InputRule } from "prosemirror-inputrules";
import { schema, taskClass } from "./schema.js";
import { smartPaste, linkMeta, linkTextMeta, linkTitleTransaction, webLinkContent, pastedImages } from "./paste.js";
import { codeBlockView, mermaidEditing, isMermaidFence } from "./mermaid.js";
import { tokens, firstWord, languageOptions, withLanguage } from "./highlight.js";
import { parse, serialize, serializeOutline, isOutlineBody, emptyOutline, webHref, mailHref, splitTitle, joinTitle, headingList, attributeSplit, attributeBlockRowsJson, editAttributes, normalizePerson, isNetWhite, textblockLines, blockEnds, lowerInvariant, unescapeNoteLink } from "./markdown.js";
import { Token, readEdits, applySet, hasFolderLine, withFolderLine, decisionReferences as decisionReferencesText, leadingMarker, label, parseReference, referenceAt, referenceMayStart, pickerQuery, pickerRows, pickerKey, pickerAttrs, copyButtonAttrs, isPrefix } from "./decisions.js";
import { readGlossary, bucketTerms, matchTerms } from "./glossary.js";
import { findWorkItems, readTip } from "./workitems.js";
import { moveQuery, moveRows, moveKey, moveAttrs, applyTodoMovesText, readMoves } from "./todomove.js";
import { noteLinkQuery, noteLinkRows, noteLinkKey, noteLinkAttrs } from "./notelinkpicker.js";
import { tableRows } from "./table.js";
import { habitsBlock, readHabits } from "./habits.js";
import { regionOf, pickerLeft } from "./region.js";

const editors = new WeakMap();

// Job 489: the sticky editor bar's height (--editor-bar-height in app.css) plus ProseMirror's default 5, so the caret
// scrolled into view never ends up under the bar.
export const EditorBarMargin = 49;

// The limits .NET checks again: NoteAttachments.MaxBytes and MaxFilesPerDrop.
const maxAttachmentBytes = 10 * 1024 * 1024;
const maxFilesPerDrop = 10;

// The pasted links an editor still waits on a title for; the oldest is dropped past this.
const maxPendingLinks = 20;

// An attachment PDF link: a plain click opens it (through .NET, in the system viewer). A web link (webHref) opens on
// Cmd/Ctrl+click (job 354); no other href is ever opened.
const attachmentPdf = /^\.attachments\/[^/\\]+\.pdf$/;

// A blob: URL for base64 bytes .NET checked (magic bytes and extension); never a URL from the note text.
function blobUrl(mime, base64) {
  const text = atob(base64);
  const bytes = new Uint8Array(text.length);
  for (let i = 0; i < text.length; i++) {
    bytes[i] = text.charCodeAt(i);
  }
  return URL.createObjectURL(new Blob([bytes], { type: mime }));
}

// An Excalidraw drawing stored next to the note (job 384); .NET renders it to an SVG and passes those bytes.
const attachmentDrawing = /^\.attachments\/[^/\\]+\.excalidraw$/;

export function isDrawingSrc(src) {
  return typeof src === "string" && attachmentDrawing.test(src);
}

// An image stored next to the note (job 691): .attachments/<one name>, not a drawing.
const attachmentImage = /^\.attachments\/[^/\\]+$/;

function isAttachmentImageSrc(src) {
  return typeof src === "string" && attachmentImage.test(src) && !isDrawingSrc(src);
}

// Job 691: asks .NET to delete the attachment image src at pos; .NET asks the user first and calls removeImage. No
// transaction here.
function askDeleteImage(dotnet, src, pos) {
  const call = dotnet.invokeMethodAsync("OnDeleteImage", src, pos);
  if (call && typeof call.catch === "function") {
    call.catch(() => {});
  }
}

// Job 691: Delete on a node-selected attachment image that has a URL only asks .NET to delete it (no transaction);
// any other selection, a placeholder and a drawing fall through to the other Delete bindings.
function imageDeleteKey(dotnet, images) {
  return state => {
    const selection = state.selection;
    if (!(selection instanceof NodeSelection) || selection.node.type !== schema.nodes.image) {
      return false;
    }
    const src = selection.node.attrs.src;
    if (!isAttachmentImageSrc(src) || !images || !images.has(src)) {
      return false;
    }
    askDeleteImage(dotnet, src, selection.from);
    return true;
  };
}

// The transaction that removes the image node at pos when it is still an image with src, else null (job 691).
function removeImageTr(state, src, pos) {
  if (!Number.isInteger(pos) || pos < 0 || pos >= state.doc.content.size) {
    return null;
  }
  const node = state.doc.nodeAt(pos);
  if (!node || node.type !== schema.nodes.image || node.attrs.src !== src) {
    return null;
  }
  return state.tr.delete(pos, pos + node.nodeSize);
}

// An image whose src .NET gave bytes for is an <img> with a blob: URL; any other stays the grey placeholder. A drawing
// with a URL also gets an "Open in Excalidraw" button under it, which only asks .NET to open the file. An attachment
// image with a URL (job 691) sits in span.image with a "Delete image" button that CSS shows only while the image is
// node-selected; its click only asks .NET to delete the image.
function imageView(editor) {
  return (node, view, getPos) => {
    const alt = node.attrs.alt || "";
    const src = node.attrs.src;
    const url = editor.images.get(src);
    if (url) {
      const img = document.createElement("img");
      img.src = url;
      img.alt = alt;
      img.title = alt;
      if (isAttachmentImageSrc(src)) {
        const wrap = document.createElement("span");
        wrap.className = "image";
        const remove = document.createElement("button");
        remove.type = "button";
        remove.className = "image-delete";
        remove.textContent = "Delete image";
        remove.setAttribute("aria-label", alt ? "Delete " + alt : "Delete image");
        remove.contentEditable = "false";
        remove.addEventListener("click", event => {
          event.preventDefault();
          event.stopPropagation();
          const pos = typeof getPos === "function" ? getPos() : undefined;
          if (Number.isInteger(pos)) {
            askDeleteImage(editor.dotnet, src, pos);
          }
        });
        wrap.appendChild(img);
        wrap.appendChild(remove);
        return {
          dom: wrap,
          selectNode() { wrap.className = "image selected"; },
          deselectNode() { wrap.className = "image"; },
          stopEvent(event) { return event.target === remove; },
          ignoreMutation() { return true; },
        };
      }
      if (!isDrawingSrc(src)) {
        return { dom: img };
      }
      const wrap = document.createElement("span");
      wrap.className = "drawing";
      const button = document.createElement("button");
      button.type = "button";
      button.className = "drawing-open";
      button.textContent = "Open in Excalidraw";
      // A name per drawing, so several drawings in one note can be told apart by a screen reader.
      button.setAttribute("aria-label", alt ? "Open " + alt + " in Excalidraw" : "Open in Excalidraw");
      button.contentEditable = "false";
      button.addEventListener("click", event => {
        event.preventDefault();
        event.stopPropagation();
        const call = editor.dotnet.invokeMethodAsync("OnAttachment", src);
        if (call && typeof call.catch === "function") {
          call.catch(() => {});
        }
      });
      wrap.appendChild(img);
      wrap.appendChild(button);
      return {
        dom: wrap,
        stopEvent(event) { return event.target === button; },
        ignoreMutation() { return true; },
      };
    }
    const span = document.createElement("span");
    span.className = "image-placeholder grey";
    span.title = node.attrs.src;
    span.textContent = alt ? "[image: " + alt + "]" : "[image]";
    return { dom: span };
  };
}

// Test hook (job 587): the list item node view for a fake document, node and decorations.
export function listItemViewTest(node, view, getPos, decorations) {
  return listItemView(node, view, getPos, decorations);
}

// Test hook (job 384): the image node view factory for a fake editor.
export function imageViewTest(editor) {
  return imageView(editor);
}

// Reads the dropped or pasted files (each at most maxAttachmentBytes; a bigger one is not read) and makes one .NET
// call: OnDrop for a drop, OnPasteImages for pasted pictures (job 435).
async function sendDrop(dotnet, files, pasted = false) {
  const count = files.length;
  const sent = [];
  if (count <= maxFilesPerDrop) {
    for (const file of files) {
      let bytes = null;
      if (file.size <= maxAttachmentBytes) {
        try {
          bytes = new Uint8Array(await file.arrayBuffer());
        } catch {
          bytes = null;
        }
      }
      sent.push({ name: file.name, size: file.size, bytes });
    }
  }
  const call = pasted ? dotnet.invokeMethodAsync("OnPasteImages", count, sent) : dotnet.invokeMethodAsync("OnDrop", count, sent);
  await call.catch(() => {});
}

// What a click at pos of doc opens (job 354): { kind: "attachment", href } for an attachment PDF link (any click),
// { kind: "web", href } for a webHref link (or, job 1004, a mailHref outlook: link) clicked with Mod (Cmd on macOS,
// Ctrl elsewhere), else null: a plain click on a web link only places the caret, and any other href is never opened.
export function linkClick(doc, pos, mod) {
  const node = doc.nodeAt(pos);
  const marks = (node ? node.marks : []).concat(doc.resolve(pos).marks());
  for (const mark of marks) {
    if (mark.type !== schema.marks.link) {
      continue;
    }
    const href = mark.attrs.href || "";
    if (attachmentPdf.test(href)) {
      return { kind: "attachment", href };
    }
    if (mod && (webHref(href) || mailHref(href))) {
      return { kind: "web", href };
    }
  }
  return null;
}

// Keys the page handles (Ctrl/Cmd+S saves, Ctrl/Cmd+K opens the palette): the editor does nothing with them and
// the keydown bubbles on to the page.
const swallow = () => true;

// The attrs of a plain list item: no task, no kind, not in progress.
const plainItem = { checked: null, kind: null, now: false };

// Enter (todo false) and Alt-Enter (todo true) in a list item: splits the innermost list item at the caret (job 727).
// Enter on a task item makes the new item, or the second half of a split, a plain item; the first half keeps its
// kind, checked and now state. Alt-Enter makes it an unchecked task of the same kind (a todo stays a todo, a checkbox a
// checkbox; a carried item's is a plain checkbox, job 330; never in progress, job 602), except that the second half of
// a done task split in the middle stays done. With the caret's paragraph empty both keys do what Enter did before job
// 727 (the empty-item handling and an unchecked task of the same kind). Of a split heading only the first half stays a
// heading (job 1106).
function splitItemCommand(todo) {
  return (state, dispatch) => {
    const { $from, $to } = state.selection;
    for (let depth = $from.depth; depth > 0; depth--) {
      const node = $from.node(depth);
      if (node.type === schema.nodes.list_item) {
        if ($from.parent.content.size === 0) {
          // An empty item may move out here, so what follows the caret is not always a second half.
          return splitListItem(schema.nodes.list_item, siblingAttrs(node))(state, dispatch);
        }
        if (node.attrs.checked === null) {
          return splitListItem(schema.nodes.list_item)(state, dispatch && (tr => {
            dispatch(plainSecondHalf(tr, $from.pos + 2));
          }));
        }
        const middle = $to.pos !== $from.end();
        const attrs = !todo ? plainItem
          : middle && node.attrs.checked ? { checked: true, kind: node.attrs.kind, now: false } : siblingAttrs(node);
        // A split in the middle copies the item's attrs, so the new item gets its attrs here (it starts two positions
        // after the caret: the closing paragraph and list item tokens).
        const at = $from.pos + 2;
        return splitListItem(schema.nodes.list_item, attrs)(state, dispatch && (tr => {
          const item = tr.doc.nodeAt(at);
          if (item !== null && item.type === schema.nodes.list_item) {
            tr.setNodeMarkup(at, null, attrs);
          }
          dispatch(plainSecondHalf(tr, at));
        }));
      }
    }
    return false;
  };
}

// Job 1106: tr with the first block of the list item at pos made a paragraph when it is a heading, so the second half of
// a split bullet never copies the heading.
function plainSecondHalf(tr, pos) {
  const item = tr.doc.nodeAt(pos);
  if (item !== null && item.type === schema.nodes.list_item && item.firstChild.type === schema.nodes.heading) {
    tr.setNodeMarkup(pos + 1, schema.nodes.paragraph);
  }
  return tr;
}

// True in a code block, in inline code or (job 977) in a link definition, whose text stays plain: no chip, no link.
function inCode(state, start) {
  const $start = state.doc.resolve(start);
  return $start.parent.type.spec.code || $start.parent.type === schema.nodes.link_definition
    || $start.marks().some(m => m.type.spec.code);
}

// True when pos starts its textblock, follows a hard break (a line break in the markdown) or follows whitespace.
function afterWhite(state, pos) {
  const $pos = state.doc.resolve(pos);
  if ($pos.parentOffset === 0) {
    return true;
  }
  const before = $pos.nodeBefore;
  if (before === null) {
    return false;
  }
  return before.type === schema.nodes.hard_break || (before.isText && isNetWhite(before.text[before.text.length - 1]));
}

// True when from..end holds only text without marks and the typed character gets none: what a mention chip replaces
// must serialize as exactly the typed characters.
function plainText(state, from, end) {
  const typed = state.storedMarks || state.doc.resolve(end).marks();
  if (typed.length > 0) {
    return false;
  }
  let plain = true;
  state.doc.nodesBetween(from, end, node => {
    if (node.isInline && (!node.isText || node.marks.length > 0)) {
      plain = false;
    }
    return true;
  });
  return plain;
}

// True when no text between from and end has the code mark.
function noCodeBetween(state, from, end) {
  let plain = true;
  state.doc.nodesBetween(from, end, node => {
    if (node.marks.some(m => m.type.spec.code)) {
      plain = false;
    }
    return true;
  });
  return plain;
}

// Job 584: a list item may now start with any block, but a list item's first block is still never wrapped in a quote
// or another list by typing ("- " there stays text, as before).
function notFirstInItem(rule) {
  return new InputRule(rule.match, (state, match, start, end) => {
    const $start = state.doc.resolve(start);
    if ($start.depth >= 2 && $start.node(-1).type === schema.nodes.list_item && $start.index(-1) === 0) {
      return null;
    }
    return rule.handler(state, match, start, end);
  });
}

function rules(outline = false) {
  const tagWord = new RegExp("(^|\\s)(#\\p{L}[\\p{L}\\p{Nd}_-]*)([\\s.,;:!?)])$", "u");
  const tagRule = new InputRule(tagWord, (state, match, start, end) => {
    const from = start + match[1].length;
    const raw = match[2];
    if (inCode(state, from) || raw.length - 1 > 50) {
      return null;
    }
    const node = schema.nodes.tag.create({ raw, tag: lowerInvariant(raw.slice(1)) });
    return state.tr.replaceWith(from, end, [node, schema.text(match[3])]);
  });
  // A typed [[..]] becomes a link; \[, \] and \\ inside it are escapes (job 957), as in markdown.js's noteLinkRule.
  const linkRule = new InputRule(/\[\[((?:\\[\[\]\\]|\\(?![\[\]\\])|[^\[\]\n\\])+)\]\]$/, (state, match, start, end) => {
    const target = unescapeNoteLink(match[1].trim());
    if (inCode(state, start) || target.length === 0 || target.length > 103 || state.doc.textBetween(start - 1, start) === "#") {
      return null;
    }
    return state.tr.replaceWith(start, end, schema.nodes.noteLink.create({ raw: match[0], target }));
  });
  // Job 354: [text](url) becomes a link on text once ")" is typed, when the parser reads it as one link to a webHref
  // URL; never in code, after "!" or "\\". The link keeps the typed characters as its source; the next character is plain.
  const webLinkRule = new InputRule(/\[[^\[\]\n\ufffc]+\]\((?:[^\s()\ufffc]|\([^\s()\ufffc]*\))+\)$/, (state, match, start, end) => {
    if (inCode(state, start) || !noCodeBetween(state, start, end)) {
      return null;
    }
    const $start = state.doc.resolve(start);
    const before = $start.parentOffset > 0 ? state.doc.textBetween(start - 1, start, "\n", "\ufffc") : "";
    const content = webLinkContent(match[0], before);
    if (content === null) {
      return null;
    }
    const outer = state.doc.resolve(start + 1).marks().filter(m => m.type !== schema.marks.link && !m.type.spec.code);
    const nodes = [];
    content.forEach(node => nodes.push(node.mark(outer.reduce((set, m) => m.addToSet(set), node.marks))));
    return state.tr.replaceWith(start, end, nodes).setStoredMarks(outer);
  });
  // @[Person name] as markdown.js and PersonParser read it: '@' at the start of the textblock or after whitespace,
  // '[', text up to the first ']' on the line, a name normalizePerson accepts; only plain text, never in code.
  const mentionRule = new InputRule(/(^|[^])@\[([^\]\n\ufffc]*)\]$/, (state, match, start, end) => {
    const from = start + match[1].length;
    const before = match[1];
    if (before === "" || before === "\ufffc" ? !afterWhite(state, from) : !isNetWhite(before)) {
      return null;
    }
    const name = normalizePerson(match[2]);
    if (name === null || inCode(state, from) || !plainText(state, from, end)) {
      return null;
    }
    return state.tr.replaceWith(from, end, schema.nodes.mention.create({ raw: match[0].slice(match[1].length), name }));
  });
  // '(' straight after a mention chip: the parser reads "@[Name](" as text, so the chip turns back into its raw text.
  const mentionParenRule = new InputRule(/\ufffc\($/, (state, match, start, end) => {
    const node = state.doc.nodeAt(start);
    if (!node || node.type !== schema.nodes.mention || start + node.nodeSize !== end) {
      return null;
    }
    return state.tr.replaceWith(start, end, schema.text(node.attrs.raw + "("));
  });
  // The block rules never fire in a code block (inputrules skips rules without inCode there) nor in inline code: the
  // builders take no options, so inCodeMark is set on each returned rule.
  const blockRules = [
    // Job 594: "> " at a bullet's start quotes that paragraph inside the item, as "> " does at a paragraph's start.
    wrappingInputRule(/^\s*>\s$/, schema.nodes.blockquote),
    notFirstInItem(wrappingInputRule(/^\s*-\s$/, schema.nodes.bullet_list)),
    notFirstInItem(wrappingInputRule(/^(\d+)\.\s$/, schema.nodes.ordered_list, m => ({ order: +m[1] }))),
    // "# " gives level 2 too: the page title is the only level-1 heading.
    textblockTypeInputRule(/^(#{1,6})\s$/, schema.nodes.heading, m => ({ level: Math.max(m[1].length, 2) })),
    // ``` and an optional language (no whitespace, no backtick) at the start of the line, then Space (job 290).
    textblockTypeInputRule(/^```([^\s`]*) $/, schema.nodes.code_block, m => ({ params: m[1] })),
    ...taskRules(outline),
  ];
  for (const rule of blockRules) {
    rule.inCodeMark = false;
  }
  return inputRules({
    rules: [
      ...blockRules,
      inlineCodeRule(),
      doubleInlineCodeRule(),
      ...markRules(),
      tagRule,
      linkRule,
      webLinkRule,
      mentionRule,
      mentionParenRule,
    ],
  });
}

// The kind, checked and now state a typed task marker stands for: "LATER" / "NOW" / "DONE" a local checkbox and
// "GLATER" / "GNOW" / "GDONE" a global todo (job 602); still the old boxes "[ ]" / "[x]" / "[X]" a local checkbox,
// "{ }" / "{x}" / "{X}" a global todo (job 329), and "[>]" an open checkbox carried to the next meeting (job 330).
function taskAttrs(box) {
  if (box === "[>]") {
    return { checked: false, kind: "carry", now: false };
  }
  const keyword = /^(G?)(LATER|NOW|DONE)$/.exec(box);
  if (keyword) {
    return { checked: keyword[2] === "DONE", kind: keyword[1] === "G" ? "global" : "local", now: keyword[2] === "NOW" };
  }
  return { checked: box[1] !== " ", kind: box[0] === "{" ? "global" : "local", now: false };
}

// A typed task marker: an old box or a Logseq keyword (job 602).
const typedTask = "(\\[[ xX>]\\]|\\{[ x]\\}|G?(?:LATER|NOW|DONE))";

// Job 329: "- [ ] ", "- [x] ", "- { } " or "- {x} " (job 330: also "- [>] "; job 602: also "- LATER ", "- GLATER "
// and the other keywords), with -, * or +, at a paragraph start, or the marker and a space at the start of an empty
// plain list item (what "- " leaves), turns the block into a task item of that kind at once. The typed text goes and
// the caret stays where it was put: right after the marker, at the item's text start.
function taskRules(outline) {
  const paragraphRule = new InputRule(new RegExp("^\\s*[-*+]\\s" + typedTask + "\\s$"), (state, match, start, end) => {
    const $start = state.doc.resolve(start);
    if ($start.parent.type !== schema.nodes.paragraph) {
      return null;
    }
    if ($start.depth >= 2 && $start.node(-1).type === schema.nodes.list_item && $start.index(-1) === 0) {
      // Job 584: at a bullet's start an outline note makes that bullet the task item; a prose note keeps the text.
      const item = $start.node(-1);
      return outline && item.attrs.checked === null
        ? state.tr.delete(start, end).setNodeMarkup($start.before(-1), null, taskAttrs(match[1]))
        : null;
    }
    const tr = state.tr.delete(start, end);
    const range = tr.doc.resolve(start).blockRange();
    const wrapping = [{ type: schema.nodes.bullet_list }, { type: schema.nodes.list_item, attrs: taskAttrs(match[1]) }];
    if (!range || !range.parent.canReplaceWith(range.startIndex, range.endIndex, schema.nodes.bullet_list)) {
      return null;
    }
    return tr.wrap(range, wrapping);
  });
  const itemRule = new InputRule(new RegExp("^" + typedTask + "\\s$"), (state, match, start, end) => {
    const $start = state.doc.resolve(start);
    const depth = $start.depth - 1;
    if ($start.parent.type !== schema.nodes.paragraph || depth < 1) {
      return null;
    }
    const item = $start.node(depth);
    if (item.type !== schema.nodes.list_item || item.attrs.checked !== null || $start.index(depth) !== 0) {
      return null;
    }
    return state.tr.delete(start, end).setNodeMarkup($start.before(depth), null, taskAttrs(match[1]));
  });
  return [paragraphRule, itemRule];
}

/**
 * The transaction that ticks or unticks the task item at pos in state; it keeps the item's kind, except that a ticked
 * carried item (- [>]) becomes a ticked checkbox (- DONE, job 330). Ticking writes DONE / GDONE, unticking LATER /
 * GLATER (job 602): an item in progress is no longer in progress either way.
 */
export function toggleTask(state, pos) {
  const node = state.doc.nodeAt(pos);
  const kind = node.attrs.kind === "carry" ? "local" : node.attrs.kind;
  return state.tr.setNodeMarkup(pos, null, { ...node.attrs, checked: !node.attrs.checked, kind, now: false });
}

/**
 * Job 602: the transaction that moves the task item at pos one step on in Logseq's cycle LATER -> NOW -> DONE ->
 * LATER (GLATER -> GNOW -> GDONE -> GLATER for a global todo; a carried item (- [>]) counts as LATER and becomes a
 * local NOW); null for a plain item.
 */
export function cycleTask(state, pos) {
  const node = state.doc.nodeAt(pos);
  if (!node || node.type !== schema.nodes.list_item || node.attrs.checked === null) {
    return null;
  }
  const kind = node.attrs.kind === "carry" ? "local" : node.attrs.kind;
  const next = node.attrs.checked
    ? { checked: false, now: false }
    : node.attrs.now ? { checked: true, now: false } : { checked: false, now: true };
  return state.tr.setNodeMarkup(pos, null, { ...node.attrs, ...next, kind });
}

// Mod-Enter (job 602): cycleTask on the innermost task item around the selection's start. In a code block, outside a
// task item or in a plain item the key is not handled, so baseKeymap's exitCode still leaves a code block.
function cycleCommand(state, dispatch) {
  const { $from } = state.selection;
  if ($from.parent.type.spec.code) {
    return false;
  }
  for (let depth = $from.depth; depth > 0; depth--) {
    const node = $from.node(depth);
    if (node.type === schema.nodes.list_item) {
      const tr = cycleTask(state, $from.before(depth));
      if (!tr) {
        return false;
      }
      if (dispatch) {
        dispatch(tr);
      }
      return true;
    }
  }
  return false;
}

// True for an open local task item: an unticked checkbox (- [ ]) or a carried one (- [>]).
function carriable(node) {
  return node.type === schema.nodes.list_item && node.attrs.checked === false
    && (node.attrs.kind === "local" || node.attrs.kind === "carry");
}

/**
 * Job 330: the transaction that marks the open checkbox at pos for the next meeting (- [ ] to - [>]) or takes the
 * mark off again (- [>] to - [ ]); null for any other item (ticked, global or plain).
 */
export function toggleCarry(state, pos) {
  const node = state.doc.nodeAt(pos);
  if (!node || !carriable(node)) {
    return null;
  }
  return state.tr.setNodeMarkup(pos, null, { ...node.attrs, kind: node.attrs.kind === "carry" ? "local" : "carry" });
}

// Mod-Alt-n (job 330): toggleCarry on the innermost task item around the selection's start. Outside a task item, or
// in a ticked or global one, nothing changes and the key is not handled (so AltGr+N, which is Ctrl+Alt+N on Windows,
// still types its letter there).
function carryCommand(state, dispatch) {
  const { $from } = state.selection;
  for (let depth = $from.depth; depth > 0; depth--) {
    const node = $from.node(depth);
    if (node.type === schema.nodes.list_item && node.attrs.checked !== null) {
      const tr = toggleCarry(state, $from.before(depth));
      if (!tr) {
        return false;
      }
      if (dispatch) {
        dispatch(tr);
      }
      return true;
    }
  }
  return false;
}

// The carry key as the platform names it, for the box's title and aria-keyshortcuts (prosemirror-keymap's Mod is
// Cmd on a Mac, Ctrl elsewhere).
const onMac = typeof navigator !== "undefined" && /Mac|iP(hone|[oa]d)/.test(navigator.platform || "");
const carryKeyTitle = onMac ? "Cmd+Option+N" : "Ctrl+Alt+N";
const carryKeyAria = onMac ? "Meta+Alt+N" : "Control+Alt+N";

// Job 1116: the same for the key that moves to the rewrite popup.
const rewriteKeyTitle = onMac ? "Cmd+Option+R" : "Ctrl+Alt+R";
const rewriteKeyAria = onMac ? "Meta+Alt+R" : "Control+Alt+R";

// `text` becomes inline code when the closing backtick is typed (job 290): a span of at least one character with no
// backtick, chip or line break, whose opening backtick follows neither a backtick nor a backslash. Never in a code
// block, never over text that already has the code mark (inCodeMark false checks the whole span), and not while a
// double-backtick span is open before it (job 1075, openDoubleRun). The next typed character gets no code mark.
function inlineCodeRule() {
  const rule = new InputRule(/(^|[^`\\])`([^`\ufffc]+)`$/, (state, match, start, end) => {
    const from = start + match[1].length;
    const $from = state.doc.resolve(from);
    // Job 977: a link definition takes no marks, so its backticks stay text.
    if (!$from.parent.type.allowsMarkType(schema.marks.code)
      || openDoubleRun(uncodedText($from.parent).slice(0, $from.parentOffset)) !== null) {
      return null;
    }
    let plain = true;
    state.doc.nodesBetween(from, end, node => {
      if (node.isInline && !node.isText) {
        plain = false;
      }
      return true;
    });
    return plain ? codeSpan(state, from, end, codeSource(state.doc, from + 1, end)) : null;
  });
  rule.inCodeMark = false;
  return rule;
}

// Job 1075: ``text`` becomes inline code when the second closing backtick is typed, so the code can hold a backtick.
// The span starts at the open double run before the caret; it is not empty and holds no chip, line break or code text.
// One space inside each fence goes when both are there and the text is not only spaces, as Markdown reads it. Where
// the rule may fire and what the next typed character gets are as for inlineCodeRule. The pattern matches only the
// closing backticks (start is the first one), because the span can be longer than the text an input rule sees.
function doubleInlineCodeRule() {
  const rule = new InputRule(/``$/, (state, match, start, end) => {
    const $close = state.doc.resolve(start);
    const parent = $close.parent;
    if (!parent.type.allowsMarkType(schema.marks.code)) {
      return null;
    }
    const text = uncodedText(parent);
    const close = $close.parentOffset;
    const open = openDoubleRun(text.slice(0, close));
    // A backtick right before or after the closing two makes a longer run, which closes nothing.
    if (open === null || !/^[^\n\ufffc]*[^`\n\ufffc]$/.test(text.slice(open + 2, close))
      || text[end - $close.start()] === "`") {
      return null;
    }
    const from = $close.start() + open;
    const before = state.doc.resolve(from).nodeBefore;
    if (before && schema.marks.code.isInSet(before.marks)) {
      return null;
    }
    const code = codeSource(state.doc, from + 2, start);
    return codeSpan(state, from, end, code !== null && isPadded(code) ? code.slice(1, -1) : code);
  });
  rule.inCodeMark = false;
  return rule;
}

// A space at both ends around more than spaces. Not one pattern: / .*[^ ].* / backtracks quadratically on long code.
function isPadded(code) {
  return code.startsWith(" ") && code.endsWith(" ") && /[^ ]/.test(code);
}

// The transaction that puts text with the code mark in place of from..end, keeping the other marks there; the next
// typed character gets no code mark. Null when text is null (codeSource refused the span).
function codeSpan(state, from, end, text) {
  if (text === null) {
    return null;
  }
  const marks = state.doc.resolve(from + 1).marks();
  const code = schema.marks.code.create();
  const tr = state.tr.replaceWith(from, end, schema.text(text, code.addToSet(marks)));
  return tr.setStoredMarks(code.removeFromSet(marks));
}

// The text of a textblock, one character per position: a chip, a line break and code-marked text count as \ufffc.
function uncodedText(block) {
  let text = "";
  block.forEach(node => {
    text += node.isText && !schema.marks.code.isInSet(node.marks) ? node.text : "\ufffc".repeat(node.nodeSize);
  });
  return text;
}

// The index of the double run (exactly two backticks, not after a backslash) in text that opens a span still open at
// its end: the last one when their number is odd, as they pair up from the start; else null.
function openDoubleRun(text) {
  const runs = [...text.matchAll(/`+/g)].filter(run => run[0].length === 2 && text[run.index - 1] !== "\\");
  return runs.length % 2 === 1 ? runs[runs.length - 1].index : null;
}

// Job 594: **text** / __text__ becomes strong and *text* / _text_ becomes em on the closing delimiter, in a paragraph,
// a heading or a list item alike. The text holds no delimiter character of its kind, no chip or line break (\ufffc),
// neither starts nor ends with whitespace and doesn't end with a backslash; the opening delimiter follows neither a
// backslash nor another delimiter character of its kind, and an underscore one no letter or digit (snake_case stays
// text). Strong comes first, so the second * of a closing ** never makes em. Never in a code block or over inline
// code (inCodeMark false), nor when the word before the opening delimiter holds "](" or "://" (a URL being typed).
// Other marks on the text stay; the next typed character gets no such mark. Job 686: ~~text~~ becomes strikethrough
// the same way (no tilde in the text, the opening ~~ after neither a backslash nor a third tilde).
function markRules() {
  const rule = (pattern, size, type) => {
    const result = new InputRule(pattern, (state, match, start, end) => {
      const from = start + match[1].length;
      const $from = state.doc.resolve(from);
      // Inside a URL being typed ("](https://x?q=*y*" or "https://x/_a_") the delimiters stay text.
      const word = match.input.slice(0, match.index + match[1].length).split(/\s/).pop();
      if (/\]\(|:\/\//.test(word)) {
        return null;
      }
      if (!$from.parent.type.allowsMarkType(type) || !noCodeBetween(state, from, end)) {
        return null;
      }
      // The typed character is the last delimiter character; the rest of the closing delimiter is in the doc.
      const close = end - (size - 1);
      const mark = type.create();
      const tr = state.tr.delete(close, end).delete(from, from + size);
      tr.addMark(from, close - size, mark);
      return tr.setStoredMarks(mark.removeFromSet(state.doc.resolve(end).marks()));
    });
    result.inCodeMark = false;
    return result;
  };
  const strong = schema.marks.strong;
  const em = schema.marks.em;
  const strike = schema.marks.strikethrough;
  return [
    rule(/(^|[^\\*])\*\*([^\s*\ufffc](?:[^*\ufffc]*[^\s*\\\ufffc])?)\*\*$/, 2, strong),
    rule(/(^|[^\\_\p{L}\p{N}])__([^\s_\ufffc](?:[^_\ufffc]*[^\s_\\\ufffc])?)__$/u, 2, strong),
    rule(/(^|[^\\*])\*([^\s*\ufffc](?:[^*\ufffc]*[^\s*\\\ufffc])?)\*$/, 1, em),
    rule(/(^|[^\\_\p{L}\p{N}])_([^\s_\ufffc](?:[^_\ufffc]*[^\s_\\\ufffc])?)_$/u, 1, em),
    rule(/(^|[^\\~])~~([^\s~\ufffc](?:[^~\ufffc]*[^\s~\\\ufffc])?)~~$/, 2, strike),
  ];
}

// The text from..to becomes as code (job 354): its characters, a whole link with a source as that source ([x](url)),
// so the code holds what was typed. Null when a link crosses from or to.
function codeSource(doc, from, to) {
  const linkOf = node => (node ? node.marks.find(m => m.type === schema.marks.link) : undefined);
  const first = linkOf(doc.resolve(from).nodeBefore);
  const after = linkOf(doc.resolve(to).nodeAfter);
  if ((first && first.isInSet(doc.resolve(from).nodeAfter ? doc.resolve(from).nodeAfter.marks : []))
    || (after && after.isInSet(doc.resolve(to).nodeBefore ? doc.resolve(to).nodeBefore.marks : []))) {
    return null;
  }
  let out = "";
  let last = null;
  doc.nodesBetween(from, to, (node, pos) => {
    if (!node.isText) {
      return true;
    }
    const link = linkOf(node);
    if (link && typeof link.attrs.raw === "string") {
      if (last === null || !link.eq(last)) {
        out += link.attrs.raw;
      }
      last = link;
      return false;
    }
    out += node.text.slice(Math.max(0, from - pos), to - pos);
    last = null;
    return false;
  });
  return out;
}

// A paragraph whose whole text is ``` or ```lang (lang: no whitespace, no backtick).
const fenceLine = /^```([^\s`]*)$/;

// Enter on a fence line (job 290): the paragraph becomes an empty code block with that language, caret inside, and
// nothing is split off. Not for text with the code mark or a paragraph that holds anything but one text node.
function enterFence(state, dispatch) {
  const { $from, $to } = state.selection;
  const para = $from.parent;
  if (para.type !== schema.nodes.paragraph || !$from.sameParent($to) || para.childCount !== 1) {
    return false;
  }
  const only = para.firstChild;
  const match = only.isText && only.marks.every(m => !m.type.spec.code) ? fenceLine.exec(only.text) : null;
  if (!match) {
    return false;
  }
  if (dispatch) {
    const start = $from.before();
    const tr = state.tr.replaceWith(start, start + para.nodeSize, schema.nodes.code_block.create({ params: match[1] }));
    tr.setSelection(TextSelection.create(tr.doc, start + 1));
    dispatch(tr.scrollIntoView());
  }
  return true;
}

// ---- Code (job 283): inline code and code blocks, their commands, syntax colours and the code-block header. ----

/** Toggles the code mark on the selection, or (empty selection) the stored mark, so the next typed text is code or not. */
export const toggleInlineCode = toggleMark(schema.marks.code);

// The text a leaf node stands for when its block becomes code: a chip's raw text, a line break, an image's markdown.
function leafText(leaf) {
  if (leaf.type === schema.nodes.hard_break) {
    return "\n";
  }
  if (typeof leaf.attrs.raw === "string") {
    return leaf.attrs.raw;
  }
  if (leaf.type === schema.nodes.image) {
    return "![" + (leaf.attrs.alt || "") + "](" + leaf.attrs.src + ")";
  }
  return "";
}

function blockText(node, to) {
  return node.textBetween(0, to === undefined ? node.content.size : to, "", leafText);
}

// A code block back to paragraphs: one per line, the selection kept on the same characters.
function codeToParagraphs(state, dispatch) {
  const { $from, $to } = state.selection;
  if (!$from.sameParent($to)) {
    return false;
  }
  const block = $from.parent;
  const start = $from.before();
  const text = block.textContent;
  const paragraphs = text.split("\n").map(line => schema.nodes.paragraph.create(null, line.length > 0 ? schema.text(line) : null));
  const $start = state.doc.resolve(start);
  if (!$start.parent.canReplace($start.index(), $start.index() + 1, Fragment.from(paragraphs))) {
    return false;
  }
  if (dispatch) {
    const at = offset => {
      const lines = text.slice(0, offset).split("\n");
      let pos = start;
      for (let i = 0; i < lines.length - 1; i++) {
        pos += paragraphs[i].nodeSize;
      }
      return pos + 1 + lines[lines.length - 1].length;
    };
    const tr = state.tr.replaceWith(start, start + block.nodeSize, paragraphs);
    tr.setSelection(TextSelection.create(tr.doc, at($from.parentOffset), at($to.parentOffset)));
    dispatch(tr.scrollIntoView());
  }
  return true;
}

/**
 * In a code block, makes each of its lines a paragraph again. Elsewhere, makes the paragraphs and headings the
 * selection touches (siblings only) one code block without a language, one line per block.
 */
export function toggleCodeBlock(state, dispatch) {
  const { $from, $to } = state.selection;
  if ($from.parent.type === schema.nodes.code_block) {
    return codeToParagraphs(state, dispatch);
  }
  const blocks = [];
  state.doc.nodesBetween($from.pos, $to.pos, (node, pos) => {
    if (node.isTextblock) {
      blocks.push({ node, pos });
      return false;
    }
    return true;
  });
  if (blocks.length === 0 || blocks.some(b => b.node.type !== schema.nodes.paragraph && b.node.type !== schema.nodes.heading)) {
    return false;
  }
  const $first = state.doc.resolve(blocks[0].pos);
  const parentStart = $first.start();
  if (blocks.some(b => state.doc.resolve(b.pos).start() !== parentStart)) {
    return false;
  }
  const texts = blocks.map(b => blockText(b.node));
  const text = texts.join("\n");
  const node = schema.nodes.code_block.create(null, text.length > 0 ? schema.text(text) : null);
  if (!$first.parent.canReplace($first.index(), $first.index() + blocks.length, Fragment.from(node))) {
    return false;
  }
  if (dispatch) {
    const last = blocks[blocks.length - 1];
    const from = blocks[0].pos;
    const offsetOf = pos => {
      let prefix = 0;
      for (let i = 0; i < blocks.length; i++) {
        const start = blocks[i].pos + 1;
        const end = blocks[i].pos + blocks[i].node.nodeSize - 1;
        if (pos <= end) {
          return prefix + (pos <= start ? 0 : blockText(blocks[i].node, pos - start).length);
        }
        prefix += texts[i].length + 1;
      }
      return text.length;
    };
    const tr = state.tr.replaceWith(from, last.pos + last.node.nodeSize, node);
    tr.setSelection(TextSelection.create(tr.doc, from + 1 + offsetOf($from.pos), from + 1 + offsetOf($to.pos)));
    dispatch(tr.scrollIntoView());
  }
  return true;
}

// Every code block of doc in document order, with its position.
function codeBlocks(doc) {
  const found = [];
  doc.descendants((node, pos) => {
    if (node.type === schema.nodes.code_block) {
      found.push({ node, pos });
      return false;
    }
    return !node.isTextblock;
  });
  return found;
}

/**
 * The indexes (document order, in newDoc) of the code blocks a transaction changed, found by scanning from both
 * ends: the blocks at the start and at the end that are the same node object in oldDoc and newDoc are unchanged
 * (prefix and suffix never overlap), and every block of newDoc between them is reported. So inserting or deleting a
 * block early in the note no longer marks every later block; a moved or copied block counts as changed. DOM-free.
 */
export function changedCodeBlocks(oldDoc, newDoc) {
  const before = codeBlocks(oldDoc);
  const after = codeBlocks(newDoc);
  const shorter = Math.min(before.length, after.length);
  let prefix = 0;
  while (prefix < shorter && after[prefix].node === before[prefix].node) {
    prefix++;
  }
  let suffix = 0;
  while (prefix + suffix < shorter
    && after[after.length - 1 - suffix].node === before[before.length - 1 - suffix].node) {
    suffix++;
  }
  const changed = [];
  for (let index = prefix; index < after.length - suffix; index++) {
    changed.push(index);
  }
  return changed;
}

// The class decorations of one code block: none for Mermaid or an unknown language.
function blockDecorations(node, pos) {
  if (isMermaidFence(node.attrs.params)) {
    return [];
  }
  return tokens(node.textContent, firstWord(node.attrs.params))
    .map(([from, to, className]) => Decoration.inline(pos + 1 + from, pos + 1 + to, { class: className }));
}

const highlightKey = new PluginKey("codeHighlight");

// Syntax colours as inline class decorations; only the blocks a transaction changed are highlighted again. The
// document (and so the saved markdown) is never touched.
function codeHighlight() {
  return new Plugin({
    key: highlightKey,
    state: {
      init(config, state) {
        const decorations = [];
        for (const { node, pos } of codeBlocks(state.doc)) {
          decorations.push(...blockDecorations(node, pos));
        }
        return DecorationSet.create(state.doc, decorations);
      },
      apply(tr, set, oldState, newState) {
        if (!tr.docChanged) {
          return set;
        }
        let next = set.map(tr.mapping, tr.doc);
        const changed = changedCodeBlocks(oldState.doc, newState.doc);
        if (changed.length === 0) {
          return next;
        }
        const blocks = codeBlocks(newState.doc);
        for (const index of changed) {
          const { node, pos } = blocks[index];
          next = next.remove(next.find(pos + 1, pos + node.nodeSize - 1));
          next = next.add(newState.doc, blockDecorations(node, pos));
        }
        return next;
      },
    },
    props: {
      decorations(state) {
        return highlightKey.getState(state);
      },
    },
  });
}

/**
 * Copies text: writeText(text) first; when it is missing, throws or rejects, execCopy(text). Resolves to "Copied", or
 * to "Can't copy" when both fail (a false result or a throw); never rejects. DOM-free.
 */
export function copyText(text, options) {
  const { writeText, execCopy } = options || {};
  const fallback = () => {
    try {
      return typeof execCopy === "function" && execCopy(text) ? "Copied" : "Can't copy";
    } catch {
      return "Can't copy";
    }
  };
  if (typeof writeText !== "function") {
    return Promise.resolve(fallback());
  }
  let written;
  try {
    written = Promise.resolve(writeText(text));
  } catch {
    return Promise.resolve(fallback());
  }
  return written.then(() => "Copied", () => fallback());
}

/** Copies text (a reference .NET built) through copyText with the page's clipboard; resolves to "Copied" or "Can't copy". */
export function copyToClipboard(text) {
  return copyText(String(text), { writeText: clipboardWrite(), execCopy: copyThroughSelection });
}

// The page's clipboard: navigator.clipboard.writeText when there is one.
function clipboardWrite() {
  const clipboard = globalThis.navigator && globalThis.navigator.clipboard;
  return clipboard && typeof clipboard.writeText === "function" ? text => clipboard.writeText(text) : undefined;
}

// The fallback copy: the text (a value, never markup) in a hidden textarea outside the editor, selected and copied.
function copyThroughSelection(text) {
  const area = document.createElement("textarea");
  area.value = text;
  area.readOnly = true;
  area.className = "code-copy-buffer";
  area.style.position = "fixed";
  area.style.left = "-10000px";
  area.style.opacity = "0";
  const active = document.activeElement;
  document.body.appendChild(area);
  try {
    area.select();
    return document.execCommand("copy");
  } finally {
    area.remove();
    if (active && typeof active.focus === "function") {
      active.focus();
    }
  }
}

// A code block that is not Mermaid: a non-editable header (language picker, Copy) above pre > code.
function plainCodeView(node, view, getPos) {
  const dom = document.createElement("div");
  dom.className = "code-block";
  const header = document.createElement("div");
  header.className = "code-header";
  header.contentEditable = "false";
  const select = document.createElement("select");
  select.className = "code-language";
  select.setAttribute("aria-label", "Language");
  const copy = document.createElement("button");
  copy.type = "button";
  copy.className = "code-copy";
  copy.textContent = "Copy";
  header.appendChild(select);
  header.appendChild(copy);
  const pre = document.createElement("pre");
  const code = document.createElement("code");
  pre.appendChild(code);
  dom.appendChild(header);
  dom.appendChild(pre);

  let shown = null;
  const fill = () => {
    if (shown === node.attrs.params) {
      return;
    }
    shown = node.attrs.params;
    const options = languageOptions(shown);
    select.replaceChildren(...options.map(o => {
      const option = document.createElement("option");
      option.value = o.value;
      option.textContent = o.label;
      return option;
    }));
    select.value = (options.find(o => o.selected) || options[0]).value;
  };
  fill();

  // One transaction, its own undo step; the dirty flag follows from the changed document.
  select.addEventListener("change", () => {
    const pos = getPos();
    const params = withLanguage(node.attrs.params, select.value);
    if (typeof pos !== "number" || params === node.attrs.params) {
      return;
    }
    view.dispatch(closeHistory(view.state.tr.setNodeMarkup(pos, null, { ...node.attrs, params })));
  });
  // Copy changes only the button's text, never the document.
  copy.addEventListener("click", event => {
    event.preventDefault();
    copyText(node.textContent, { writeText: clipboardWrite(), execCopy: copyThroughSelection }).then(label => {
      copy.textContent = label;
    });
  });
  copy.addEventListener("mouseleave", () => {
    copy.textContent = "Copy";
  });

  return {
    dom,
    contentDOM: code,
    update(next) {
      if (next.type !== node.type || isMermaidFence(next.attrs.params)) {
        return false;
      }
      node = next;
      fill();
      return true;
    },
    stopEvent(event) { return header.contains(event.target); },
    ignoreMutation(mutation) {
      if (header.contains(mutation.target)) {
        return true;
      }
      return mutation.type !== "selection" && !code.contains(mutation.target) && mutation.target !== pre;
    },
  };
}

// Mermaid fences keep their diagram view; every other code block gets the header.
function codeView(node, view, getPos) {
  return codeBlockView(node, view, getPos) || plainCodeView(node, view, getPos);
}

// A line break: "\n" in a code block, a hard_break node anywhere else.
const lineBreak = chainCommands(newlineInCode, (state, dispatch) => {
  if (dispatch) {
    dispatch(state.tr.replaceSelectionWith(schema.nodes.hard_break.create()).scrollIntoView());
  }
  return true;
});

// Tab in a code block (job 447). Tab indents by two spaces and Shift-Tab removes up to two spaces or one tab, on the
// lines the selection touches. Esc in a code block lets the next Tab or Shift-Tab through to the browser (focus moves
// on); any other key or a selection or text change takes that back.
const escapeKey = new PluginKey("codeEscape");
const IndentUnit = "  ";

function escapePlugin() {
  return new Plugin({
    key: escapeKey,
    state: {
      init: () => false,
      apply: (tr, value) => {
        const meta = tr.getMeta(escapeKey);
        if (meta !== undefined) {
          return meta;
        }
        return tr.selectionSet || tr.docChanged ? false : value;
      },
    },
    props: {
      handleKeyDown(view, event) {
        if (["Shift", "Control", "Alt", "Meta", "Tab"].includes(event.key)) {
          return false;
        }
        const key = event.key === "Esc" ? "Escape" : event.key;
        if (escapeUsed(view.state, key, false)) {
          event.stopPropagation();
        }
        noteKey(view.state, key, tr => view.dispatch(tr));
        return false;
      },
    },
  });
}

// Job 659: whether the editor uses an Escape itself (it closes an open completion list, or the caret is in a code
// block). Such an Escape stops at the editor, so it never reaches NoteEditor's .note-editor keydown, where Escape
// ends focus mode (NoteEditor.OnEscape); every other Escape bubbles on.
function escapeUsed(state, key, listOpen) {
  return key === "Escape" && (listOpen === true || inCodeBlock(state));
}

function inCodeBlock(state) {
  const { $from, $to } = state.selection;
  return $from.parent.type === schema.nodes.code_block && $from.sameParent($to);
}

// Escape in a code block sets the flag; any other key (Tab and Shift-Tab clear it themselves) clears it.
function noteKey(state, key, dispatch) {
  const escaped = escapeKey.getState(state) === true;
  if (key === "Escape" && inCodeBlock(state)) {
    if (!escaped) {
      dispatch(state.tr.setMeta(escapeKey, true));
    }
  } else if (escaped && key !== "Tab" && key !== "Shift-Tab") {
    dispatch(state.tr.setMeta(escapeKey, false));
  }
}

// Start offsets (in the block's text) of the lines the selection touches; a selection ending at a line start leaves
// that line out.
function touchedLines(state) {
  const { $from, $to, empty } = state.selection;
  const text = $from.parent.textContent;
  const starts = [];
  let at = 0;
  for (const line of text.split("\n")) {
    starts.push(at);
    at += line.length + 1;
  }
  const from = $from.parentOffset;
  const to = $to.parentOffset;
  const result = [];
  for (let i = 0; i < starts.length; i++) {
    const end = i + 1 < starts.length ? starts[i + 1] - 1 : text.length;
    const touched = empty ? from >= starts[i] && from <= end : starts[i] < to && end >= from;
    if (touched) {
      result.push(starts[i]);
    }
  }
  return { text, starts: result, base: $from.start() };
}

function indentCode(state, dispatch) {
  if (!inCodeBlock(state)) {
    return false;
  }
  if (dispatch) {
    const sel = state.selection;
    if (sel.empty) {
      dispatch(state.tr.insertText(IndentUnit).scrollIntoView());
      return true;
    }
    const { starts, base } = touchedLines(state);
    const tr = state.tr;
    for (const start of starts.slice().reverse()) {
      tr.insert(base + start, schema.text(IndentUnit));
    }
    const anchor = tr.mapping.map(sel.anchor, sel.anchor <= sel.head ? 1 : -1);
    const head = tr.mapping.map(sel.head, sel.head < sel.anchor ? 1 : -1);
    dispatch(tr.setSelection(TextSelection.create(tr.doc, anchor, head)).scrollIntoView());
  }
  return true;
}

function outdentCode(state, dispatch) {
  if (!inCodeBlock(state)) {
    return false;
  }
  if (dispatch) {
    const { text, starts, base } = touchedLines(state);
    const tr = state.tr;
    for (const start of starts.slice().reverse()) {
      let remove = 0;
      if (text[start] === "\t") {
        remove = 1;
      } else {
        while (remove < 2 && text[start + remove] === " ") {
          remove++;
        }
      }
      if (remove > 0) {
        tr.delete(base + start, base + start + remove);
      }
    }
    dispatch(tr.docChanged ? tr.scrollIntoView() : state.tr);
  }
  return true;
}

// Tab or Shift-Tab: after Esc in a code block the key is left to the browser (and the flag cleared). Otherwise the key
// is always handled (job 644): when neither the code nor the list command can act (the first item, a plain paragraph)
// nothing changes, and focus never moves on to a chip or out of the editor.
function tabCommand(codeCommand, listCommand) {
  const chain = chainCommands(codeCommand, listCommand);
  return (state, dispatch) => {
    if (escapeKey.getState(state) === true) {
      if (dispatch) {
        dispatch(state.tr.setMeta(escapeKey, false));
      }
      return false;
    }
    chain(state, dispatch);
    return true;
  };
}

// Shift-Tab outside a code block (job 644): a nested list item moves one level out; a top-level one (no list item
// around it) is left as it is, so the key only ever outdents within the list and never ends it.
function liftNestedItem(state, dispatch) {
  const $from = state.selection.$from;
  let items = 0;
  for (let depth = $from.depth; depth > 0; depth--) {
    if ($from.node(depth).type === schema.nodes.list_item) {
      items++;
    }
  }
  return items >= 2 && liftListItem(schema.nodes.list_item)(state, dispatch);
}

// Job 596: Del on an empty paragraph outside a list item, with a block after it, removes only that paragraph (one
// undo step) and puts the caret at the start of the next block's first textblock. baseKeymap's joinForward would lift
// the first item of a list below into the empty line instead. Every other case returns false, so baseKeymap runs.
function deleteEmptyLine(state, dispatch) {
  const { $from, empty } = state.selection;
  if (!empty || $from.parent.type !== schema.nodes.paragraph || $from.parent.content.size > 0 || $from.depth < 1) {
    return false;
  }
  const container = $from.node($from.depth - 1);
  if (container.type === schema.nodes.list_item || $from.index($from.depth - 1) + 1 >= container.childCount) {
    return false;
  }
  if (dispatch) {
    const start = $from.before();
    const tr = state.tr.delete(start, $from.after());
    const next = Selection.findFrom(tr.doc.resolve(start), 1, true) || Selection.near(tr.doc.resolve(start), 1);
    dispatch(tr.setSelection(next).scrollIntoView());
  }
  return true;
}

// The editor's own key bindings, in front of baseKeymap. Enter in a code block is a newline first, so a code block in
// a list item never splits the item; Mod-Enter (baseKeymap's exitCode) still leaves the block. Enter after a task with
// text gives a plain item; Alt-Enter (job 727) gives the next task instead, and on any other line runs what Enter runs
// there (baseKeymap's Enter included). pointEnter (job 1110) and bulletEnter (job 1106) run before the split, as in
// outline mode.
function editorKeys() {
  return {
    "Mod-z": undo,
    "Shift-Mod-z": redo,
    "Mod-y": redo,
    "Mod-b": toggleMark(schema.marks.strong),
    "Mod-i": toggleMark(schema.marks.em),
    "Shift-Mod-x": toggleMark(schema.marks.strikethrough),
    "Mod-e": toggleInlineCode,
    "Mod-`": toggleInlineCode,
    "Mod-Alt-c": toggleCodeBlock,
    "Mod-Alt-n": carryCommand,
    // Job 1116: to the rewrite popup.
    "Mod-Alt-r": focusRewrite,
    "Mod-Enter": cycleCommand,
    "Enter": chainCommands(newlineInCode, enterFence, pointEnterCommand(false), collapsedEnterCommand(false),
      bulletEnterCommand(false), splitItemCommand(false)),
    "Alt-Enter": chainCommands(newlineInCode, enterFence, pointEnterCommand(true), collapsedEnterCommand(true),
      bulletEnterCommand(true), splitItemCommand(true), baseKeymap["Enter"]),
    "Tab": tabCommand(indentCode, sinkListItem(schema.nodes.list_item)),
    "Shift-Tab": tabCommand(outdentCode, liftNestedItem),
    "Shift-Ctrl-0": setBlockType(schema.nodes.paragraph),
    "Mod-s": swallow,
    "Mod-k": swallow,
    "Ctrl-k": swallow,
    "Mod-p": swallow,
    "Ctrl-p": swallow,
    "Shift-Enter": lineBreak,
    // Job 596: Del on an empty line above a list keeps the list.
    "Delete": deleteEmptyLine,
    // Job 587: collapse and expand the bullet holding the caret.
    "Mod-ArrowUp": collapseKeyCommand(true),
    "Mod-ArrowDown": collapseKeyCommand(false),
    // Job 692: the arrow keys into a previewed table's hidden source.
    "ArrowDown": tableArrow("down"),
    "ArrowRight": tableArrow("right"),
    "ArrowUp": tableArrow("up"),
    "ArrowLeft": tableArrow("left"),
  };
}

// ---- Job 584: outline notes. Every top-level block is a bullet of one bullet list. ----

// The innermost list item around the selection's start whose list is a bullet or ordered list, as { depth, item,
// list, index }: item at depth, its list at depth - 1 and its index there; null outside a list.
function itemAt($pos) {
  for (let depth = $pos.depth; depth > 1; depth--) {
    if ($pos.node(depth).type === schema.nodes.list_item) {
      return { depth, item: $pos.node(depth), list: $pos.node(depth - 1), index: $pos.index(depth - 1) };
    }
  }
  return null;
}

// True when the item holds only one empty paragraph (no text, no children).
function emptyItem(item) {
  return item.childCount === 1 && item.firstChild.type === schema.nodes.paragraph && item.firstChild.content.size === 0;
}

// The attrs of a new task sibling of item (Alt-Enter, or Enter with an empty first paragraph, job 727): an unchecked
// task of the same kind for a task item (a carried one: a plain checkbox), as splitItemCommand; null for a plain item.
function siblingAttrs(item) {
  if (item.attrs.checked === null) {
    return null;
  }
  return { checked: false, kind: item.attrs.kind === "carry" ? "local" : item.attrs.kind, now: false };
}

// Job 1106: the Enter (todo false) and Alt-Enter (todo true) rules that outline and ordinary notes share, for a caret in
// a block directly in a list item. An empty sub-bullet with more bullets below it on its level stays as it is, because
// moving it out would take those along. At the end of a block with a nested list after it in the item, a new empty item
// becomes that list's first one, unless the item is collapsed. At the start of a heading a new empty item goes above
// and the heading's item keeps everything (a heading further down in its item starts the new item instead). The new item
// is plain on Enter and a task (siblingAttrs) on Alt-Enter. Anything else is left to the next binding.
function bulletEnterCommand(todo) {
  return (state, dispatch) => bulletEnter(state, dispatch, todo);
}

function bulletEnter(state, dispatch, todo) {
  const { $from, $to, empty } = state.selection;
  const found = itemAt($from);
  if (found === null || $from.depth !== found.depth + 1 || !$from.sameParent($to) || $from.parent.type.spec.code) {
    return false;
  }
  const { depth, item, list, index } = found;
  const size = $from.parent.content.size;
  if (empty && size === 0 && item.childCount === 1 && index < list.childCount - 1
    && $from.node(depth - 2).type === schema.nodes.list_item) {
    return true;
  }
  const attrs = todo ? siblingAttrs(item) : plainItem;
  const start = $from.before(depth);
  if (empty && $from.parentOffset === size && !isCollapsed(state, start)) {
    let pos = $from.after();
    for (let i = $from.index(depth) + 1; i < item.childCount; i++) {
      const block = item.child(i);
      if (block.type === schema.nodes.bullet_list || block.type === schema.nodes.ordered_list) {
        if (dispatch) {
          insertItem(state, dispatch, pos + 1, attrs);
        }
        return true;
      }
      pos += block.nodeSize;
    }
  }
  if ($from.parent.type !== schema.nodes.heading || $from.parentOffset !== 0 || $to.parentOffset === size) {
    return false;
  }
  if (dispatch) {
    const tr = state.tr.delete($from.pos, $to.pos);
    if ($from.index(depth) === 0) {
      tr.insert(start, schema.nodes.list_item.create(attrs, schema.nodes.paragraph.create()));
    } else {
      tr.split($from.before(), 1, [{ type: schema.nodes.list_item, attrs }]);
    }
    dispatch(tr.scrollIntoView());
  }
  return true;
}

// Job 1110: Enter (todo false) and Alt-Enter (todo true) in a pro or con of an option (optionPoints). A split of its own
// item would put the new one a level deeper, where Core doesn't read it, so the bullet around it is split instead: the
// new point is on the same side and written "- + x" or "- - x" too. An empty point becomes a plain empty bullet, to type
// "+ x" or "- x" in or to leave with Enter. At the end of a point with sub-bullets that show, bulletEnter runs.
function pointEnterCommand(todo) {
  return (state, dispatch) => pointEnter(state, dispatch, todo);
}

function pointEnter(state, dispatch, todo) {
  const { $from, $to, empty } = state.selection;
  const found = itemAt($from);
  if (found === null || found.index !== 0 || !found.list.attrs.side || $from.depth !== found.depth + 1
    || !$from.sameParent($to) || $from.parent.type.spec.code) {
    return false;
  }
  const { depth, item, list } = found;
  const listAt = $from.before(depth - 1);
  if (!optionPoints(state.doc).some(point => point.pos === listAt)) {
    return false;
  }
  const size = $from.parent.content.size;
  if (size === 0) {
    if (list.childCount > 1 || !emptyItem(item)) {
      return false;
    }
    if (dispatch) {
      const tr = state.tr.replaceWith(listAt, listAt + list.nodeSize, schema.nodes.paragraph.create());
      dispatch(tr.setSelection(TextSelection.create(tr.doc, listAt + 1)).scrollIntoView());
    }
    return true;
  }
  const outerAt = $from.before(depth - 2);
  if (empty && $from.parentOffset === size && $from.index(depth) + 1 < item.childCount
    && !isCollapsed(state, $from.before(depth)) && !isCollapsed(state, outerAt)) {
    return false;
  }
  if (dispatch) {
    const attrs = todo ? siblingAttrs(item) : plainItem;
    const tr = state.tr.delete($from.pos, $to.pos);
    if ($from.index(depth) === 0 && $from.parentOffset === 0 && $to.parentOffset < size) {
      // Before the text: an empty point goes above and the caret stays at the text.
      const above = schema.nodes.list_item.create(attrs, schema.nodes.paragraph.create());
      tr.insert(outerAt, schema.nodes.list_item.create(plainItem, list.type.create(list.attrs, above)));
    } else {
      tr.split($from.pos, 4, [{ type: schema.nodes.list_item, attrs: plainItem }, { type: list.type, attrs: list.attrs },
        { type: schema.nodes.list_item, attrs }, { type: schema.nodes.paragraph }]);
    }
    dispatch(tr.scrollIntoView());
  }
  return true;
}

// Dispatches a new empty list item with attrs inserted at pos, the caret in it.
function insertItem(state, dispatch, pos, attrs) {
  const tr = state.tr.insert(pos, schema.nodes.list_item.create(attrs, schema.nodes.paragraph.create()));
  tr.setSelection(TextSelection.create(tr.doc, pos + 2));
  dispatch(tr.scrollIntoView());
}

// Enter (todo false) and Alt-Enter (todo true) in outline mode. A fence line becomes a code block in its bullet
// (enterFence); in a code block the editor's Enter adds a line. Then the rules shared with ordinary notes run
// (pointEnter, bulletEnter). An empty nested bullet moves one level out; an empty top-level one stays (the list never
// ends). At the end of a bullet's first block, when it has no sub-bullets or is collapsed, an empty sibling follows the
// bullet: after a task with text a plain bullet on Enter and an unchecked task of the same kind on Alt-Enter (job 727),
// after an empty first paragraph a task as before; elsewhere the bullet is split at the caret (splitItemCommand).
function outlineEnterCommand(todo) {
  return (state, dispatch) => outlineEnter(state, dispatch, todo);
}

function outlineEnter(state, dispatch, todo) {
  if (state.selection.$from.parent.type.spec.code) {
    return false;
  }
  if (enterFence(state, dispatch)) {
    return true;
  }
  const { $from, empty } = state.selection;
  const found = itemAt($from);
  if (found === null) {
    return false;
  }
  if (pointEnter(state, dispatch, todo) || bulletEnter(state, dispatch, todo)) {
    return true;
  }
  if (empty && emptyItem(found.item)) {
    if (found.depth > 2) {
      return liftListItem(schema.nodes.list_item)(state, dispatch);
    }
    return true;
  }
  if (empty && $from.depth === found.depth + 1 && $from.index(found.depth) === 0 && $from.parentOffset === $from.parent.content.size) {
    if (dispatch) {
      insertItem(state, dispatch, $from.after(found.depth), newSiblingAttrs(found.item, $from.parent, todo));
    }
    return true;
  }
  return splitItemCommand(todo)(state, dispatch) || true;
}

// The attrs of the sibling Enter (todo false) or Alt-Enter (todo true) adds after item whose first block is first: a
// task (siblingAttrs) on Alt-Enter or when first is empty, as before job 727; else a plain item.
function newSiblingAttrs(item, first, todo) {
  return todo || first.content.size === 0 ? siblingAttrs(item) : plainItem;
}

// Tab and Shift-Tab in outline mode: in a code block (or after Esc there) the editor's own binding runs; otherwise the
// bullet moves with its children, and a bullet that can't move is left as it is with the key handled.
function outlineTab(state, dispatch) {
  if (escapeKey.getState(state) === true || inCodeBlock(state) || itemAt(state.selection.$from) === null) {
    return false;
  }
  sinkListItem(schema.nodes.list_item)(state, dispatch);
  return true;
}

function outlineShiftTab(state, dispatch) {
  if (escapeKey.getState(state) === true || inCodeBlock(state)) {
    return false;
  }
  const found = itemAt(state.selection.$from);
  if (found === null) {
    return false;
  }
  if (found.depth > 2) {
    liftListItem(schema.nodes.list_item)(state, dispatch);
  }
  return true;
}

// Backspace at the start of a bullet's first block (an empty selection). A task bullet first becomes a plain one
// (job 1072). A plain bullet's text joins the end of the bullet above (the previous textblock) and its children go
// under that bullet. The note's first bullet is removed when it is empty and a bullet follows it (the caret goes to
// that one's start), else nothing changes. Each change is an undo step of its own. Code blocks keep the editor's own
// Backspace.
function outlineBackspace(state, dispatch) {
  const { $from, empty } = state.selection;
  if (!empty || $from.parentOffset !== 0 || $from.parent.type.spec.code) {
    return false;
  }
  const found = itemAt($from);
  if (found === null || $from.depth !== found.depth + 1 || $from.index(found.depth) !== 0) {
    return false;
  }
  const start = $from.before(found.depth);
  if (found.item.attrs.checked !== null) {
    if (dispatch) {
      // Attribute steps, not setNodeMarkup: that replaces the item's start, which would drop its collapsed mark.
      const tr = state.tr;
      for (const [name, value] of Object.entries(plainItem)) {
        tr.setNodeAttribute(start, name, value);
      }
      dispatch(closeHistory(tr).scrollIntoView());
    }
    return true;
  }
  const before = Selection.findFrom(state.doc.resolve(start), -1, true);
  if (before === null || before.from >= start) {
    if (dispatch && found.depth === 2 && found.index === 0 && found.list.childCount > 1 && emptyItem(found.item)) {
      const tr = state.tr.delete(start, $from.after(found.depth));
      tr.setSelection(Selection.near(tr.doc.resolve(start), 1));
      dispatch(closeHistory(tr).scrollIntoView());
    }
    return true;
  }
  const $target = before.$from;
  if ($target.parent.type.spec.code) {
    return false;
  }
  const above = itemAt($target);
  if (above === null) {
    return false;
  }
  if (dispatch) {
    const end = $from.after(found.depth);
    const text = $from.parent.content;
    const rest = found.item.content.cut($from.parent.nodeSize);
    const target = $target.pos;
    const tr = state.tr;
    if (found.index === 0) {
      // The bullet above is the parent: the children take the bullet's place in its list.
      const items = [];
      rest.forEach(block => {
        if (block.type === schema.nodes.bullet_list || block.type === schema.nodes.ordered_list) {
          block.forEach(item => items.push(item));
        } else {
          items.push(schema.nodes.list_item.create(null, block));
        }
      });
      if (items.length === 0 && found.list.childCount === 1) {
        tr.delete($from.before(found.depth - 1), $from.after(found.depth - 1));
      } else {
        tr.replaceWith(start, end, items);
      }
    } else {
      tr.delete(start, end);
      if (rest.size > 0) {
        tr.insert($target.end(above.depth), rest);
      }
    }
    tr.insert(target, text);
    tr.setSelection(TextSelection.create(tr.doc, target));
    dispatch(closeHistory(tr).scrollIntoView());
  }
  return true;
}

// Alt-Up (dir -1) and Alt-Down (dir 1) in outline mode: the bullet with its children swaps places with the sibling
// before or after it, as one undo step; the first or last sibling stays where it is.
function outlineMove(dir) {
  return (state, dispatch) => {
    const { $from, $to } = state.selection;
    const found = itemAt($from);
    if (found === null) {
      return false;
    }
    const start = $from.before(found.depth);
    const end = $from.after(found.depth);
    const other = found.index + dir;
    if (other < 0 || other >= found.list.childCount || $to.pos > end) {
      return true;
    }
    if (dispatch) {
      const sibling = found.list.child(other);
      const tr = state.tr;
      let shift;
      if (dir < 0) {
        tr.replaceWith(start - sibling.nodeSize, end, [found.item, sibling]);
        shift = -sibling.nodeSize;
      } else {
        tr.replaceWith(start, end + sibling.nodeSize, [sibling, found.item]);
        shift = sibling.nodeSize;
      }
      const { anchor, head } = state.selection;
      tr.setSelection(TextSelection.create(tr.doc, anchor + shift, head + shift));
      dispatch(closeHistory(tr).scrollIntoView());
    }
    return true;
  };
}

/** The keys of outline mode, in front of editorKeys. */
function outlineKeys() {
  return {
    "Enter": outlineEnterCommand(false),
    "Alt-Enter": outlineEnterCommand(true),
    "Tab": outlineTab,
    "Shift-Tab": outlineShiftTab,
    "Backspace": outlineBackspace,
    "Alt-ArrowUp": outlineMove(-1),
    "Alt-ArrowDown": outlineMove(1),
  };
}

// The transaction that makes doc one bullet list again: every other top-level block is wrapped in a bullet, an ordered
// list becomes a bullet list and neighbouring lists are joined. Null when doc already is one bullet list.
function outlineFix(state) {
  const doc = state.doc;
  if (doc.childCount === 1 && doc.firstChild.type === schema.nodes.bullet_list) {
    return null;
  }
  const tr = state.tr;
  let pos = doc.content.size;
  for (let i = doc.childCount - 1; i >= 0; i--) {
    const child = doc.child(i);
    pos -= child.nodeSize;
    if (child.type === schema.nodes.ordered_list) {
      tr.setNodeMarkup(pos, schema.nodes.bullet_list, { tight: child.attrs.tight });
    } else if (child.type !== schema.nodes.bullet_list) {
      const range = new NodeRange(tr.doc.resolve(pos), tr.doc.resolve(pos + child.nodeSize), 0);
      tr.wrap(range, [{ type: schema.nodes.bullet_list }, { type: schema.nodes.list_item }]);
    }
  }
  let boundary = 0;
  const bounds = [];
  for (let i = 0; i < tr.doc.childCount - 1; i++) {
    boundary += tr.doc.child(i).nodeSize;
    bounds.push(boundary);
  }
  for (const at of bounds.reverse()) {
    tr.join(at);
  }
  return tr;
}

// Outline mode's plugin: keeps the document one bullet list after every change, and pastes plain text of two or more
// lines as bullets.
function outlinePlugin() {
  return new Plugin({
    appendTransaction(transactions, oldState, newState) {
      return transactions.some(tr => tr.docChanged) ? outlineFix(newState) : null;
    },
    props: {
      handlePaste(view, event) {
        const data = event && event.clipboardData;
        const tr = data ? outlinePaste(view.state, data.getData("text/plain")) : null;
        if (tr === null) {
          return false;
        }
        view.dispatch(tr.setMeta("paste", true).setMeta("uiEvent", "paste"));
        return true;
      },
    },
  });
}

// A leading "- ", "* " or "+ " (after any indentation) of a pasted line.
const pastedBullet = /^[ \t]*(?:[-*+][ \t]+)?/;

// The transaction that pastes text of two or more non-empty lines as that many sibling bullets after the caret's
// bullet (which they replace when it is empty), one per line: leading whitespace and one bullet marker dropped, blank
// lines left out, the text as typed. Null for one line, outside a bullet or in code (the usual paste runs then).
export function outlinePaste(state, text) {
  if (typeof text !== "string") {
    return null;
  }
  const lines = text.replace(/\r\n?/g, "\n").split("\n")
    .map(line => line.replace(pastedBullet, "").replace(/[ \t]+$/, ""))
    .filter(line => line.length > 0);
  const { $from } = state.selection;
  const found = itemAt($from);
  if (lines.length < 2 || found === null || $from.parent.type.spec.code) {
    return null;
  }
  const items = lines.map(line => schema.nodes.list_item.create(null, schema.nodes.paragraph.create(null, schema.text(line))));
  const start = $from.before(found.depth);
  const end = $from.after(found.depth);
  const tr = state.tr;
  let at;
  if (emptyItem(found.item) && found.item.attrs.checked === null) {
    tr.replaceWith(start, end, items);
    at = start;
  } else {
    tr.insert(end, items);
    at = end;
  }
  const last = items[items.length - 1];
  const caret = at + items.reduce((size, item) => size + item.nodeSize, 0) - last.nodeSize + 2 + last.firstChild.content.size;
  tr.setSelection(TextSelection.create(tr.doc, caret));
  return tr.scrollIntoView();
}

// ---- Job 587: collapsed bullets. A bullet list item with sub-items can be collapsed: its nested lists are hidden. ----
// The state is a sorted list of the collapsed items' start positions, mapped through every transaction and never part
// of the document, so the note's Markdown, its dirty state and the undo history never change by it. .NET keeps it as
// index paths (collapsedPaths) in collapsed-bullets.json.
// Job 693: the selection never ends inside hidden sub-items. A plain caret move (a selection-only transaction) that
// lands there skips them: forward to the first visible text after the outermost collapsed item, else to the end of
// that item's first block. A jump (jumpTransaction, the collapseRevealKey meta) or a document change (an edit, undo,
// redo) that lands there expands every collapsed item hiding the selection instead (collapseAppend).

const collapseKey = new PluginKey("collapse");
// The meta of a jump to a place the user asked to see: hidden sub-items holding the selection are expanded.
const collapseRevealKey = new PluginKey("collapseReveal");

// The most paths mount reads and the longest path, as .NET's CollapsedBulletsStore checks them.
const maxCollapsedPaths = 1000;
const maxPathLength = 64;
const collapsedPath = /^\d+(\.\d+)*$/;

/** True when item (a list_item) holds a nested list: it has sub-items. */
function hasSubItems(item) {
  let found = false;
  item.forEach(child => {
    if (child.type === schema.nodes.bullet_list || child.type === schema.nodes.ordered_list) {
      found = true;
    }
  });
  return found;
}

// True when the node at pos of doc is a list item of a bullet list with sub-items: only such an item collapses.
function collapsibleAt(doc, pos) {
  if (!Number.isInteger(pos) || pos < 0 || pos >= doc.content.size) {
    return false;
  }
  const $pos = doc.resolve(pos);
  const node = $pos.nodeAfter;
  return node !== null && node.type === schema.nodes.list_item && $pos.parent.type === schema.nodes.bullet_list
    && hasSubItems(node);
}

// The index path of the node starting at pos: the child indices from the doc down to it, joined by ".".
function pathOf(doc, pos) {
  const $pos = doc.resolve(pos);
  const parts = [];
  for (let depth = 0; depth <= $pos.depth; depth++) {
    parts.push($pos.index(depth));
  }
  return parts.join(".");
}

// The start position of the node path names in doc, or -1 when it names none.
function posOfPath(doc, path) {
  if (typeof path !== "string" || path.length === 0 || path.length > maxPathLength || !collapsedPath.test(path)) {
    return -1;
  }
  let node = doc;
  let pos = -1;
  for (const part of path.split(".")) {
    const index = Number(part);
    if (!Number.isSafeInteger(index) || index >= node.childCount) {
      return -1;
    }
    let start = pos + 1;
    for (let i = 0; i < index; i++) {
      start += node.child(i).nodeSize;
    }
    pos = start;
    node = node.child(index);
  }
  return pos;
}

// The sorted, distinct positions of the items paths names that can collapse in doc; any other path is ignored.
function positionsOf(doc, paths) {
  const found = new Set();
  if (Array.isArray(paths)) {
    for (const path of paths.slice(0, maxCollapsedPaths)) {
      const pos = posOfPath(doc, path);
      if (pos >= 0 && collapsibleAt(doc, pos)) {
        found.add(pos);
      }
    }
  }
  return Array.from(found).sort((a, b) => a - b);
}

/** The collapsed items of state as index paths, sorted (ordinal); [] without the collapse plugin. */
function collapsedPaths(state) {
  const value = collapseKey.getState(state);
  if (!value) {
    return [];
  }
  return value.collapsed.map(pos => pathOf(state.doc, pos)).sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
}

// The node decorations of every item that can collapse: no attributes (the list item view draws its classes), only
// the spec { bulletParent, collapsed } the view reads.
function collapseDecorations(doc, collapsed) {
  const set = new Set(collapsed);
  const decorations = [];
  doc.descendants((node, pos, parent) => {
    if (node.isTextblock) {
      return false;
    }
    if (node.type === schema.nodes.list_item && parent.type === schema.nodes.bullet_list && hasSubItems(node)) {
      decorations.push(Decoration.node(pos, pos + node.nodeSize, {}, { bulletParent: true, collapsed: set.has(pos) }));
    }
    return true;
  });
  return DecorationSet.create(doc, decorations);
}

function collapseValue(doc, collapsed) {
  return { collapsed, decorations: collapseDecorations(doc, collapsed) };
}

// The plugin: starts with the items paths names, maps them through every change (an item whose start was deleted, or
// that lost its last sub-item, is no longer collapsed) and applies a transaction's { pos, collapsed } meta, or its
// { expand } meta (a list of item positions to expand, job 693). Its appendTransaction keeps the selection visible.
function collapsePlugin(paths) {
  return new Plugin({
    key: collapseKey,
    state: {
      init(config, state) {
        return collapseValue(state.doc, positionsOf(state.doc, paths));
      },
      apply(tr, value, oldState, newState) {
        const meta = tr.getMeta(collapseKey);
        if (!tr.docChanged && !meta) {
          return value;
        }
        const next = new Set();
        for (const pos of value.collapsed) {
          // assoc 1: an insert exactly at an item's start (a bullet added above it) moves the mark on with the item;
          // the collapsibleAt filter below drops it if it then sits on anything but a bullet item with sub-items.
          const mapped = tr.mapping.mapResult(pos, 1);
          if (!mapped.deleted) {
            next.add(mapped.pos);
          }
        }
        if (meta && Number.isInteger(meta.pos)) {
          if (meta.collapsed) {
            next.add(meta.pos);
          } else {
            next.delete(meta.pos);
          }
        }
        if (meta && Array.isArray(meta.expand)) {
          for (const pos of meta.expand) {
            next.delete(pos);
          }
        }
        const collapsed = Array.from(next).filter(pos => collapsibleAt(newState.doc, pos)).sort((a, b) => a - b);
        if (!tr.docChanged && collapsed.length === value.collapsed.length && collapsed.every((pos, i) => pos === value.collapsed[i])) {
          return value;
        }
        return collapseValue(newState.doc, collapsed);
      },
    },
    appendTransaction(transactions, oldState, newState) {
      return collapseAppend(transactions, oldState, newState);
    },
    props: {
      decorations(state) {
        return collapseKey.getState(state).decorations;
      },
    },
  });
}

// Job 693: true when the nested list of the item at `at` of doc strictly holds pos (as collapseTransaction's inside).
function subItemsHold(doc, at, pos) {
  const item = doc.nodeAt(at);
  let inside = false;
  let start = at + 1;
  if (item !== null) {
    item.forEach(child => {
      const end = start + child.nodeSize;
      if ((child.type === schema.nodes.bullet_list || child.type === schema.nodes.ordered_list) && pos > start && pos < end) {
        inside = true;
      }
      start = end;
    });
  }
  return inside;
}

// Job 693: the outermost collapsed item of state whose nested list strictly holds pos, as { pos, node }, or null.
function hiddenBy(state, pos) {
  const value = collapseKey.getState(state);
  // The positions are sorted, so the first item that holds pos is the outermost one.
  const at = value ? value.collapsed.find(start => subItemsHold(state.doc, start, pos)) : undefined;
  return at === undefined ? null : { pos: at, node: state.doc.nodeAt(at) };
}

// Job 693: where a plain caret move into the sub-items hidden by item (from hiddenBy) goes: forward, the first text
// position after the item that no collapsed item hides; otherwise, or when there is none, the end of the item's first
// block.
function skipTarget(state, item, forward) {
  const doc = state.doc;
  if (forward) {
    let after = item.pos + item.node.nodeSize;
    while (after <= doc.content.size) {
      const found = Selection.findFrom(doc.resolve(after), 1, true);
      if (found === null) {
        break;
      }
      const hider = hiddenBy(state, found.head);
      if (hider === null) {
        return found.head;
      }
      after = hider.pos + hider.node.nodeSize;
    }
  }
  const first = item.node.firstChild;
  return first.isTextblock ? item.pos + first.nodeSize : Selection.near(doc.resolve(item.pos + 1)).head;
}

// Job 693: the fix after transactions that set the selection or changed the doc, or null. A doc change or the reveal
// meta expands every collapsed item hiding the selection's from or to, nested ones too (one { expand } meta, no undo
// step); a selection-only move skips the hidden sub-items. An AllSelection is left alone.
function collapseAppend(transactions, oldState, newState) {
  if (!collapseKey.getState(newState) || !transactions.some(tr => tr.selectionSet || tr.docChanged)) {
    return null;
  }
  const selection = newState.selection;
  if (selection instanceof AllSelection) {
    return null;
  }
  const reveal = transactions.some(tr => tr.docChanged || tr.getMeta(collapseRevealKey));
  if (reveal) {
    const { from, to } = selection;
    const expand = collapseKey.getState(newState).collapsed
      .filter(at => subItemsHold(newState.doc, at, from) || subItemsHold(newState.doc, at, to));
    if (expand.length === 0) {
      return null;
    }
    return newState.tr.setMeta(collapseKey, { expand }).setMeta("addToHistory", false);
  }
  const headItem = hiddenBy(newState, selection.head);
  const anchorItem = selection instanceof TextSelection ? hiddenBy(newState, selection.anchor) : null;
  if (headItem === null && anchorItem === null) {
    return null;
  }
  const head = headItem === null
    ? selection.head
    : skipTarget(newState, headItem, selection.head > oldState.selection.head);
  const anchor = selection instanceof TextSelection && anchorItem === null ? selection.anchor : head;
  return newState.tr.setSelection(TextSelection.create(newState.doc, anchor, head)).setMeta("addToHistory", false);
}

/** Job 693: a jump to pos (heading, line, decision): the caret there, the reveal meta and scrollIntoView. */
function jumpTransaction(state, pos) {
  return state.tr.setSelection(TextSelection.create(state.doc, pos)).setMeta(collapseRevealKey, true).scrollIntoView();
}

/** True when the item at pos of state is collapsed. */
function isCollapsed(state, pos) {
  const value = collapseKey.getState(state);
  return !!value && value.collapsed.includes(pos);
}

// The transaction that collapses (collapsed true) or expands the item at pos, or null when it can't (no collapse
// plugin, not an item with sub-items, already so). No document change and no undo step. Collapsing with the selection
// inside its sub-items puts the caret at the end of the item's first block.
function collapseTransaction(state, pos, collapsed) {
  if (!collapseKey.getState(state) || !collapsibleAt(state.doc, pos) || isCollapsed(state, pos) === collapsed) {
    return null;
  }
  const tr = state.tr.setMeta(collapseKey, { pos, collapsed }).setMeta("addToHistory", false);
  if (collapsed) {
    const item = state.doc.nodeAt(pos);
    const { from, to } = state.selection;
    let inside = false;
    let start = pos + 1;
    item.forEach(child => {
      const end = start + child.nodeSize;
      if ((child.type === schema.nodes.bullet_list || child.type === schema.nodes.ordered_list)
        && ((from > start && from < end) || (to > start && to < end))) {
        inside = true;
      }
      start = end;
    });
    if (inside) {
      const first = item.firstChild;
      tr.setSelection(first.isTextblock
        ? TextSelection.create(state.doc, pos + first.nodeSize)
        : Selection.near(state.doc.resolve(pos + 1)));
    }
  }
  return tr;
}

/** The transaction of a click on the toggle of the item at pos: collapses or expands it; null when it can't. */
function toggleCollapse(state, pos) {
  return collapseTransaction(state, pos, !isCollapsed(state, pos));
}

// Mod-ArrowUp (collapsed true) and Mod-ArrowDown: the innermost list item holding the caret collapses or expands.
// Inside a list the key is always handled (an item without sub-items, or already so, stays); outside it is not.
function collapseKeyCommand(collapsed) {
  return (state, dispatch) => {
    const found = itemAt(state.selection.$from);
    if (found === null || !collapseKey.getState(state)) {
      return false;
    }
    const tr = collapseTransaction(state, state.selection.$from.before(found.depth), collapsed);
    if (tr && dispatch) {
      dispatch(tr.scrollIntoView());
    }
    return true;
  };
}

// Enter (todo false) and Alt-Enter (todo true) at the end of a collapsed item's first block (an empty selection): a new
// empty sibling follows the item, whose sub-items stay inside it and stay hidden. After a task with text it is a plain
// item on Enter and an unchecked task of the same kind on Alt-Enter (job 727); after an empty first block a task, as
// before. Anything else is left to the next binding.
function collapsedEnterCommand(todo) {
  return (state, dispatch) => collapsedEnter(state, dispatch, todo);
}

function collapsedEnter(state, dispatch, todo) {
  const { $from, empty } = state.selection;
  if (!empty || $from.parent.type.spec.code || !collapseKey.getState(state)) {
    return false;
  }
  const found = itemAt($from);
  if (found === null || $from.depth !== found.depth + 1 || $from.index(found.depth) !== 0
    || $from.parentOffset !== $from.parent.content.size || !isCollapsed(state, $from.before(found.depth))) {
    return false;
  }
  if (dispatch) {
    insertItem(state, dispatch, $from.after(found.depth), newSiblingAttrs(found.item, $from.parent, todo));
  }
  return true;
}

// The collapse decoration of a list item view's outer decorations: { bulletParent, collapsed }.
function bulletState(decorations) {
  for (const decoration of decorations || []) {
    if (decoration && decoration.spec && decoration.spec.bulletParent) {
      return { parent: true, collapsed: decoration.spec.collapsed === true };
    }
  }
  return { parent: false, collapsed: false };
}

const collapseKeyTitle = onMac ? "Cmd+Up" : "Ctrl+Up";
const expandKeyTitle = onMac ? "Cmd+Down" : "Ctrl+Down";

// Tells .NET the collapsed paths when they differ from the last ones reported (or opened with): once per transaction
// that changed them, as a JSON array of path strings.
function reportCollapsed(editor) {
  const json = JSON.stringify(collapsedPaths(editor.view.state));
  if (json !== editor.collapsedJson) {
    editor.collapsedJson = json;
    editor.dotnet.invokeMethodAsync("OnCollapsed", json).catch(() => {});
  }
}

// A task item: a clickable box (not an input, so the browser never toggles it on its own) and the content. Job 587:
// an item with sub-items (its collapse decoration) has the classes has-children and, while collapsed, collapsed, and a
// toggle (span.bullet-toggle) in front whose mouse down collapses or expands it.
function listItemView(node, view, getPos, decorations) {
  const dom = document.createElement("li");
  const content = document.createElement("div");
  let box = null;
  let toggle = null;
  let bullet = bulletState(decorations);
  const paintToggle = () => {
    if (!bullet.parent) {
      if (toggle !== null) {
        dom.removeChild(toggle);
        toggle = null;
      }
      return;
    }
    if (toggle === null) {
      toggle = document.createElement("span");
      toggle.className = "bullet-toggle";
      toggle.setAttribute("role", "button");
      toggle.contentEditable = "false";
      toggle.addEventListener("mousedown", event => {
        event.preventDefault();
        const pos = getPos();
        if (typeof pos === "number") {
          const tr = toggleCollapse(view.state, pos);
          if (tr) {
            view.dispatch(tr);
          }
        }
      });
      dom.insertBefore(toggle, dom.firstChild);
    }
    toggle.setAttribute("aria-expanded", bullet.collapsed ? "false" : "true");
    toggle.setAttribute("aria-label", bullet.collapsed ? "Expand" : "Collapse");
    toggle.title = bullet.collapsed ? "Expand (" + expandKeyTitle + ")" : "Collapse (" + collapseKeyTitle + ")";
  };
  const paint = () => {
    const classes = node.attrs.checked === null ? [] : [taskClass(node)];
    if (bullet.parent) {
      classes.push("has-children");
    }
    if (bullet.collapsed) {
      classes.push("collapsed");
    }
    dom.className = classes.join(" ");
    paintToggle();
    if (box) {
      // Job 602: an item in progress (NOW / GNOW) is half ticked.
      box.setAttribute("aria-checked", node.attrs.checked ? "true" : node.attrs.now ? "mixed" : "false");
      // Job 330: an open local box names how to carry it to the next meeting (or take that back).
      if (carriable(node)) {
        const action = node.attrs.kind === "carry" ? "keep it in this meeting" : "carry it to the next meeting";
        box.setAttribute("aria-keyshortcuts", carryKeyAria);
        box.title = "Right-click or " + carryKeyTitle + ": " + action;
      } else {
        box.removeAttribute("aria-keyshortcuts");
        box.removeAttribute("title");
      }
    }
  };
  if (node.attrs.checked !== null) {
    const global = node.attrs.kind === "global";
    box = document.createElement("span");
    box.className = "task-box";
    box.setAttribute("role", "checkbox");
    // Job 329: the kind is named, not only coloured (job 730: a global todo's bullet is the accent colour, with no
    // marker of its own). Job 330: a carried box is named too, not only shown by its arrow.
    box.setAttribute("aria-label", global ? "Todo" : node.attrs.kind === "carry" ? "Next meeting" : "Checkbox");
    box.contentEditable = "false";
    box.addEventListener("mousedown", event => {
      event.preventDefault();
      const pos = getPos();
      if (typeof pos === "number") {
        view.dispatch(toggleTask(view.state, pos));
      }
    });
    // Job 330: a right click on an open local box carries it to the next meeting (or back) and shows no text menu;
    // on any other box, and anywhere else in the editor, the platform menu stays.
    box.addEventListener("contextmenu", event => {
      const pos = getPos();
      if (typeof pos !== "number" || !carriable(node)) {
        return;
      }
      event.preventDefault();
      const tr = toggleCarry(view.state, pos);
      if (tr) {
        view.dispatch(tr);
      }
    });
    dom.appendChild(box);
    content.className = "task-body";
  }
  dom.appendChild(content);
  paint();
  return {
    dom,
    contentDOM: content,
    update(next, nextDecorations) {
      if (next.type !== node.type
        || (next.attrs.checked === null) !== (node.attrs.checked === null)
        || next.attrs.kind !== node.attrs.kind) {
        return false;
      }
      node = next;
      bullet = bulletState(nextDecorations);
      paint();
      return true;
    },
    stopEvent(event) { return (box !== null && event.target === box) || (toggle !== null && event.target === toggle); },
    ignoreMutation(mutation) {
      return (box !== null && mutation.target === box) || (toggle !== null && mutation.target === toggle);
    },
  };
}

// ---- Job 692: table preview. A paragraph that holds a Markdown table (tableRows) is drawn as a table while neither
// selection end is in it; its source comes back as soon as the cursor enters it. Decorations only: the document, the
// saved Markdown, the dirty state and the undo history never change by it. ----

const tablePreviewKey = new PluginKey("tablePreview");

// Every paragraph of doc (top level, in a list item or a blockquote) whose text is a table, in document order, as
// { pos, node, text, table }. Code blocks hold no paragraph, so a table in one is never found.
function tableParagraphs(doc) {
  const found = [];
  doc.descendants((node, pos) => {
    if (node.type === schema.nodes.paragraph) {
      const text = blockText(node);
      const table = text.indexOf("|") === -1 ? null : tableRows(text);
      if (table !== null) {
        found.push({ pos, node, text, table });
      }
      return false;
    }
    return !node.isTextblock;
  });
  return found;
}

// True when the paragraph at pos holds the selection's anchor or head (strictly inside its content).
function holdsSelection(selection, pos, node) {
  const inside = at => at >= pos + 1 && at <= pos + node.nodeSize - 1;
  return inside(selection.anchor) || inside(selection.head);
}

// The tables of the state that are drawn as tables: the found ones that hold neither selection end.
function previewedTables(state) {
  const found = tablePreviewKey.getState(state);
  return (found || []).filter(entry => !holdsSelection(state.selection, entry.pos, entry.node));
}

// The table widget's DOM: div.table-preview > table > thead/tbody > tr > th/td, built with createElement and
// textContent only (cell text never becomes markup), not editable. A mouse down on it puts the caret at the start of
// the table paragraph's content (the paragraph at the widget's position) and focuses the view.
function tablePreviewDom(view, getPos, table) {
  const dom = document.createElement("div");
  dom.className = "table-preview";
  dom.contentEditable = "false";
  const grid = document.createElement("table");
  const row = (cellsOf, tag) => {
    const tr = document.createElement("tr");
    cellsOf.forEach((text, i) => {
      const cell = document.createElement(tag);
      cell.textContent = text;
      if (table.align[i] !== null) {
        cell.className = "align-" + table.align[i];
      }
      tr.appendChild(cell);
    });
    return tr;
  };
  const head = document.createElement("thead");
  head.appendChild(row(table.header, "th"));
  grid.appendChild(head);
  const body = document.createElement("tbody");
  for (const cellsOf of table.rows) {
    body.appendChild(row(cellsOf, "td"));
  }
  grid.appendChild(body);
  dom.appendChild(grid);
  dom.addEventListener("mousedown", event => {
    event.preventDefault();
    const pos = getPos();
    const node = typeof pos === "number" ? view.state.doc.nodeAt(pos) : null;
    if (node !== null && node.type === schema.nodes.paragraph) {
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, pos + 1)));
    }
    view.focus();
  });
  return dom;
}

// The preview's decorations: per previewed table a node decoration that hides its source and, at its position, the
// table widget in front of it.
function tablePreviewDecorations(state) {
  const decorations = [];
  for (const entry of previewedTables(state)) {
    decorations.push(Decoration.widget(entry.pos, (view, getPos) => tablePreviewDom(view, getPos, entry.table), {
      side: -1,
      ignoreSelection: true,
      key: "table-preview:" + entry.text,
      stopEvent: event => /^(mouse|click|dblclick)/.test(event.type),
    }));
    decorations.push(Decoration.node(entry.pos, entry.pos + entry.node.nodeSize, { class: "table-source-hidden" },
      { tablePreview: true }));
  }
  return DecorationSet.create(state.doc, decorations);
}

// The table preview plugin: its state is the table paragraphs of the document, found again only when it changes.
function tablePreview() {
  return new Plugin({
    key: tablePreviewKey,
    state: {
      init: (config, state) => tableParagraphs(state.doc),
      apply: (tr, found, before, after) => (tr.docChanged ? tableParagraphs(after.doc) : found),
    },
    props: {
      decorations: tablePreviewDecorations,
    },
  });
}

// True when the caret is at the edge of its textblock in dir: view.endOfTextblock in the page; without a view (the
// test hooks) at the textblock's end (down, right) or start (up, left).
function atTextblockEdge(state, view, dir) {
  if (view && typeof view.endOfTextblock === "function") {
    return view.endOfTextblock(dir);
  }
  const $head = state.selection.$head;
  return dir === "down" || dir === "right" ? $head.parentOffset === $head.parent.content.size : $head.parentOffset === 0;
}

// The arrow keys around a previewed table (its source is hidden, so the browser would skip it): at the end edge of the
// textblock right before one, down and right put the caret at the table paragraph's start; at the start edge of the
// textblock right after one, up and left put it at its end. Elsewhere not handled, and neither where a completion list
// may be open at the caret (pickerRange, moveRange, noteLinkRange), so the list's own arrow keys (a plugin after the keymaps) still run.
function tableArrow(dir) {
  const forward = dir === "down" || dir === "right";
  return (state, dispatch, view) => {
    const selection = state.selection;
    if (!(selection instanceof TextSelection) || !selection.empty || !selection.$head.parent.isTextblock) {
      return false;
    }
    if (pickerRange(state) !== null || moveRange(state) !== null || noteLinkRange(state) !== null) {
      return false;
    }
    const $head = selection.$head;
    const $edge = state.doc.resolve(forward ? $head.after() : $head.before());
    const next = Selection.findFrom($edge, forward ? 1 : -1, true);
    if (next === null || next.$head.parent.type !== schema.nodes.paragraph) {
      return false;
    }
    const pos = next.$head.before();
    const table = tablePreviewKey.getState(state);
    const entry = table ? table.find(item => item.pos === pos) : null;
    if (!entry || !atTextblockEdge(state, view, dir)) {
      return false;
    }
    if (dispatch) {
      const at = forward ? pos + 1 : pos + entry.node.nodeSize - 1;
      dispatch(state.tr.setSelection(TextSelection.create(state.doc, at)).scrollIntoView());
    }
    return true;
  };
}

// The state of the table hooks: markdown with the ⟦ ⟧ selection, with the preview plugin.
function tableState(markdown) {
  const { state } = markedState(markdown);
  return state.reconfigure({ plugins: [...state.plugins, tablePreview()] });
}

// Each table paragraph of state as the hooks report it, in document order.
function tablesShown(state) {
  const hidden = new Set();
  tablePreviewDecorations(state).find().forEach(decoration => {
    if (decoration.spec.tablePreview) {
      hidden.add(decoration.from);
    }
  });
  return tablePreviewKey.getState(state).map(entry => ({
    text: entry.text,
    shown: hidden.has(entry.pos) ? "table" : "source",
    align: entry.table.align,
    header: entry.table.header,
    rows: entry.table.rows,
  }));
}

// The text of the textblock holding the caret, and the caret's offset in it.
function caretAt(state) {
  const $head = state.selection.$head;
  return { caretText: blockText($head.parent), caretOffset: $head.parentOffset };
}

/**
 * Test hook (job 692): markdown with the ⟦ ⟧ selection (a lone ⟦ caret) opened with the table preview, as JSON:
 * { tables: [{ text, shown: "table" | "source", align, header, rows }] in document order, markdown (serialize of the
 * doc), dirty (the doc changed since it opened, after a selection transaction through the plugins) }. DOM-free.
 */
export function tablePreviewJson(markdown) {
  let state = tableState(markdown);
  const start = state.doc;
  state = state.applyTransaction(state.tr.setSelection(state.selection)).state;
  return JSON.stringify({ tables: tablesShown(state), markdown: serialize(state.doc), dirty: !state.doc.eq(start) });
}

/**
 * Test hook (job 692): the key (as the page's keymaps: editorKeys, then baseKeymap) on markdown with the ⟦ caret and
 * the table preview, as JSON { handled, caretText, caretOffset, shown (each table's shown after the key) }. DOM-free.
 */
export function tableKeyJson(markdown, key) {
  let state = tableState(markdown);
  const name = String(key);
  const commands = [editorKeys()[name], baseKeymap[name]].filter(Boolean);
  const handled = commands.length > 0 && chainCommands(...commands)(state, tr => { state = state.apply(tr); });
  return JSON.stringify({ handled, ...caretAt(state), shown: tablesShown(state).map(table => table.shown) });
}

/**
 * Test hook (job 692): builds the index-th table paragraph's widget (document order) against the test's fake
 * document (elements with children and listeners arrays, as listItemViewTest's tests use), then sends its mousedown
 * listeners one event. Returns JSON { dom (tag, className, contentEditable, textContent, listeners, children, as a
 * tree), prevented (preventDefault calls), focused (view.focus calls), caretText, caretOffset, shown }.
 */
export function tableWidgetTest(markdown, index) {
  let state = tableState(markdown);
  const entry = tablePreviewKey.getState(state)[index];
  let focused = 0;
  const view = {
    get state() { return state; },
    dispatch(tr) { state = state.apply(tr); },
    focus() { focused++; },
  };
  const dom = tablePreviewDom(view, () => entry.pos, entry.table);
  const describe = element => ({
    tag: element.tagName,
    className: element.className,
    contentEditable: element.contentEditable,
    textContent: element.textContent,
    listeners: (element.listeners || []).map(listener => listener.type),
    children: (element.children || []).map(describe),
  });
  const tree = describe(dom);
  const event = { prevented: 0, preventDefault() { this.prevented++; } };
  for (const listener of dom.listeners || []) {
    if (listener.type === "mousedown") {
      listener.listener(event);
    }
  }
  return JSON.stringify({ dom: tree, prevented: event.prevented, focused, ...caretAt(state),
    shown: tablesShown(state).map(table => table.shown) });
}

// ---- Job 1182: habit ticks. In a daily note the first textblock that holds only {{habits}} (habits.js, never in a
// code block) is drawn as one checkbox per habit .NET sent (setHabits) while neither selection end is in it; its
// source comes back as soon as the cursor enters it. A tick calls OnHabitToggled and .NET keeps it in habits.json:
// decorations only, so the document, the saved Markdown, the dirty state and the undo history never change by it. ----

const habitsKey = new PluginKey("habits");

// The checkboxes of each drawn habits widget by habit id (its div.habits as the key), so setHabits can put the stored
// ticks back on the boxes ProseMirror keeps.
const habitBoxes = new WeakMap();

// The habits widget's key: the problem, or the ids and names, never the ticks. A tick changes no key, so ProseMirror
// keeps the drawn widget (and the focus on its checkbox) and setHabits sets each box's checked in place
// (syncHabitBoxes); a rename, an added or a removed habit draws the widget again.
function habitsWidgetKey(habits) {
  return "habits:" + JSON.stringify(habits.problem !== undefined
    ? { problem: habits.problem }
    : habits.habits.map(habit => [habit.id, habit.name]));
}

// Puts the ticks of habits on the checkboxes of the widget dom (the stored state: after a refused or failed change the
// box shows what is stored again). A box without a habit in habits stays as it is.
function syncHabitBoxes(dom, habits) {
  const boxes = habitBoxes.get(dom);
  if (boxes === undefined || habits === null || habits.habits === undefined) {
    return;
  }
  for (const habit of habits.habits) {
    const box = boxes.get(habit.id);
    if (box !== undefined) {
      box.checked = habit.ticked;
    }
  }
}

// The text shown in a widget while the graph has no habit yet.
const HabitsNoneText = "No habits yet. Add them in Settings.";

// Job 1184: the small title at the top of every habits widget, inside its frame.
const HabitsTitleText = "Habits";

// The habits widget's DOM: div.habits (a thin frame, editor.css) with a small p.habits-title first, then one
// label.habit per habit, one per line (a real checkbox with data-id, drawn as a todo box by editor.css, then the name
// as text), the grey no-habits line or one red p.habits-problem, built with createElement and textContent only (a name
// never becomes markup), not editable. A change of a checkbox calls OnHabitToggled(id, checked) on dotnet; a mouse
// down on the div itself or its title (not on a habit) puts the caret into the {{habits}} line at the widget's
// position, so it can be edited.
function habitsDom(view, getPos, habits, dotnet) {
  const dom = document.createElement("div");
  dom.className = "habits";
  dom.contentEditable = "false";
  const title = document.createElement("p");
  title.className = "habits-title";
  title.textContent = HabitsTitleText;
  dom.appendChild(title);
  if (habits.problem !== undefined) {
    const problem = document.createElement("p");
    problem.className = "habits-problem red";
    problem.textContent = habits.problem;
    dom.appendChild(problem);
  } else if (habits.habits.length === 0) {
    const none = document.createElement("p");
    none.className = "habits-none grey";
    none.textContent = HabitsNoneText;
    dom.appendChild(none);
  }
  const boxes = new Map();
  habitBoxes.set(dom, boxes);
  for (const habit of habits.habits || []) {
    const label = document.createElement("label");
    label.className = "habit";
    const box = document.createElement("input");
    box.type = "checkbox";
    box.checked = habit.ticked;
    box.setAttribute("data-id", habit.id);
    boxes.set(habit.id, box);
    box.addEventListener("change", () => {
      dotnet.invokeMethodAsync("OnHabitToggled", habit.id, box.checked === true).catch(() => {});
    });
    const name = document.createElement("span");
    name.className = "habit-name";
    name.textContent = habit.name;
    label.appendChild(box);
    label.appendChild(name);
    dom.appendChild(label);
  }
  dom.addEventListener("mousedown", event => {
    if (event.target !== dom && event.target !== title) {
      return;
    }
    event.preventDefault();
    const pos = getPos();
    const node = typeof pos === "number" ? view.state.doc.nodeAt(pos) : null;
    if (node !== null && node.isTextblock) {
      view.dispatch(view.state.tr.setSelection(TextSelection.create(view.state.doc, pos + 1)));
    }
    view.focus();
  });
  return dom;
}

// The habits decorations of state: while editor.habits is set and the {{habits}} line holds neither selection end, a
// node decoration that hides its source and, at its position, the widget in front of it.
function habitsDecorations(state, editor) {
  const block = habitsKey.getState(state);
  const habits = editor.habits;
  if (habits === null || block === null || holdsSelection(state.selection, block.pos, block.node)) {
    return DecorationSet.empty;
  }
  return DecorationSet.create(state.doc, [
    Decoration.widget(block.pos, (view, getPos) => habitsDom(view, getPos, habits, editor.dotnet), {
      side: -1,
      ignoreSelection: true,
      key: habitsWidgetKey(habits),
      stopEvent: () => true,
    }),
    Decoration.node(block.pos, block.pos + block.node.nodeSize, { class: "habits-source-hidden" }, { habits: true }),
  ]);
}

// The habits plugin: its state is the {{habits}} line of the document, found again only when the document changes.
function habitsPlugin(editor) {
  return new Plugin({
    key: habitsKey,
    state: {
      init: (config, state) => habitsBlock(state.doc, node => blockText(node)),
      apply: (tr, found, before, after) => (tr.docChanged ? habitsBlock(after.doc, node => blockText(node)) : found),
    },
    props: {
      decorations(state) { return habitsDecorations(state, editor); },
    },
  });
}

// What the habits hooks report of state: "widget" (drawn), "source" (the line is shown as text) or "none" (no line).
function habitsShown(state, editor) {
  if (habitsKey.getState(state) === null) {
    return "none";
  }
  return habitsDecorations(state, editor).find().some(d => d.spec.habits) ? "widget" : "source";
}

/**
 * Test hook (job 1182), DOM-free: markdown with the ⟦ ⟧ selection opened with history and the habits plugin (one edit
 * made first at the document's end, so there is an undo step), then json applied as setHabits applies it (null:
 * none), as JSON { shown ("widget", "source" or "none"), text (the {{habits}} line's text, or null), accepted
 * (setHabits' answer), markdown, sameDoc, undoBefore, undoAfter, changed }.
 */
export function habitsJson(markdown, json) {
  const editor = { habits: null, dotnet: null };
  let { state } = markedState(markdown);
  state = state.reconfigure({ plugins: [...state.plugins, habitsPlugin(editor)] });
  state = state.apply(state.tr.insertText(" x", Selection.atEnd(state.doc).from));
  const before = state;
  const habits = json === null ? null : readHabits(json);
  const accepted = json === null || habits !== null;
  if (accepted) {
    editor.habits = habits;
  }
  const tr = state.tr.setMeta(habitsKey, {}).setMeta("addToHistory", false);
  state = state.apply(tr);
  const block = habitsKey.getState(state);
  return JSON.stringify({
    shown: habitsShown(state, editor),
    text: block === null ? null : blockText(block.node),
    accepted,
    markdown: serialize(state.doc),
    sameDoc: state.doc.eq(before.doc),
    undoBefore: undoDepth(before),
    undoAfter: undoDepth(state),
    changed: tr.docChanged,
  });
}

/**
 * Test hook (job 1182): builds the habits widget for markdown (with the ⟦ caret) and json against the test's
 * fake document (elements with children, listeners and attributes), then sends each checkbox's change listeners one
 * event (checked flipped first) and the div's mousedown listeners one event on the div itself, then (job 1184) one on
 * its title and one on its first habit label. Then again (json when left out) is put on the same boxes as setHabits
 * puts it. Returns JSON { dom (tag, className, contentEditable, textContent, type, checked, attributes, listeners,
 * children, as a tree), calls ([method, id, ticked] per OnHabitToggled), prevented and focused (after the press on
 * the div), titlePrevented, labelPrevented (null without a habit), caretText, markdown, dirty, checkedAfter (each
 * box's checked after again),
 * sameKey (json and again give the same widget key, so ProseMirror keeps the drawn widget) }.
 */
export function habitsWidgetTest(markdown, json, again) {
  let { state } = markedState(markdown);
  const start = state.doc;
  const block = habitsBlock(state.doc, node => blockText(node));
  const calls = [];
  const dotnet = { invokeMethodAsync(method, ...args) { calls.push([method, ...args]); return Promise.resolve(); } };
  let focused = 0;
  const view = {
    get state() { return state; },
    dispatch(tr) { state = state.apply(tr); },
    focus() { focused++; },
  };
  const dom = habitsDom(view, () => block.pos, readHabits(json), dotnet);
  const describe = element => ({
    tag: element.tagName,
    className: element.className,
    contentEditable: element.contentEditable,
    textContent: element.textContent,
    type: element.type === undefined ? null : element.type,
    checked: element.checked === undefined ? null : element.checked,
    attributes: element.attributes || {},
    listeners: (element.listeners || []).map(listener => listener.type),
    children: (element.children || []).map(describe),
  });
  const tree = describe(dom);
  const boxes = [];
  const collect = element => {
    if (element.type === "checkbox") {
      boxes.push(element);
    }
    (element.children || []).forEach(collect);
  };
  collect(dom);
  for (const box of boxes) {
    box.checked = !box.checked;
    for (const listener of box.listeners || []) {
      if (listener.type === "change") {
        listener.listener({ target: box });
      }
    }
  }
  const press = target => {
    const event = { target, prevented: 0, preventDefault() { this.prevented++; } };
    for (const listener of dom.listeners || []) {
      if (listener.type === "mousedown") {
        listener.listener(event);
      }
    }
    return event.prevented;
  };
  const prevented = press(dom);
  const pressedFocus = focused;
  const titlePrevented = press(dom.children[0]);
  const labels = dom.children.filter(child => child.className === "habit");
  const labelPrevented = labels.length === 0 ? null : press(labels[0]);
  const next = readHabits(again === undefined || again === null ? json : again);
  syncHabitBoxes(dom, next);
  return JSON.stringify({ dom: tree, calls, prevented, focused: pressedFocus, titlePrevented, labelPrevented,
    caretText: caretAt(state).caretText,
    markdown: serialize(state.doc), dirty: !state.doc.eq(start), checkedAfter: boxes.map(box => box.checked === true),
    sameKey: next !== null && habitsWidgetKey(readHabits(json)) === habitsWidgetKey(next) });
}

// Decisions (jobs 343 and 349). A transaction that replays a save's marker edits: kept out of the undo history, and no
// OnChanged (the text was just saved).
const decisionEditMeta = "decisionEdits";
const decisionKey = new PluginKey("decisions");
const maxTitleLength = 1000;

// The text of a textblock with one char per document position (every leaf one U+FFFC) and its code-marked runs.
function positionText(node) {
  let text = "";
  const code = [];
  node.forEach(child => {
    const start = text.length;
    if (child.isText) {
      text += child.text;
      if (child.marks.some(mark => mark.type.name === "code")) {
        code.push([start, text.length]);
      }
    } else {
      text += "￼";
    }
  });
  return { text, code };
}

// The marker that starts a paragraph's text and is followed by more of the paragraph (a decision), or null.
function paragraphMarker(node) {
  if (node.type.name !== "paragraph") {
    return null;
  }
  const { text, code } = positionText(node);
  if (code.some(([from]) => from === 0)) {
    return null;
  }
  const found = leadingMarker(text);
  return found !== null && text.slice(found.end).trim().length > 0 ? found : null;
}

// Job 1110: the pros and cons of doc that DecisionOptions reads, as { pos, node } of their lists (attrs.side): each starts
// a bullet one level below an option, and the options are the bullets of the lists right after a ?d paragraph. Those of
// a decided question (!d) count too, so they look the same after the decision.
function optionPoints(doc) {
  const points = [];
  const options = (list, listPos) => list.forEach((option, offset) => {
    const first = option.firstChild;
    if (first.isTextblock && leadingMarker(positionText(first).text) !== null) {
      return;
    }
    option.forEach((below, belowOffset, index) => {
      if (below.type !== schema.nodes.bullet_list) {
        return;
      }
      below.forEach((item, itemOffset, i) => {
        // A list that starts the option is its text ("- - x"), not a level below it.
        if ((index > 0 || i > 0) && item.attrs.checked === null && item.firstChild.attrs.side) {
          points.push({ pos: listPos + 1 + offset + 1 + belowOffset + 1 + itemOffset + 1, node: item.firstChild });
        }
      });
    });
  });
  const scan = (parent, start, markers) => parent.forEach((node, offset, index) => {
    const pos = start + offset;
    if (node.type === schema.nodes.bullet_list || node.type === schema.nodes.ordered_list) {
      const bullets = node.type === schema.nodes.bullet_list;
      node.forEach((item, itemOffset) => scan(item, pos + 1 + itemOffset + 1, bullets && item.attrs.checked === null));
    } else if ((index > 0 || markers) && paragraphMarker(node) !== null) {
      let at = pos + node.nodeSize;
      for (let i = index + 1; i < parent.childCount && parent.child(i).type === schema.nodes.bullet_list; i++) {
        options(parent.child(i), at);
        at += parent.child(i).nodeSize;
      }
    }
  });
  scan(doc, 0, true);
  return points;
}

/** Test hook (job 1110): the pros and cons of markdown drawn with a sign, as JSON [[side, text of the first]]. DOM-free. */
export function optionPointsJson(markdown) {
  return JSON.stringify(optionPoints(parse(String(markdown)))
    .map(({ node }) => [node.attrs.side, node.firstChild.firstChild.textContent]));
}

// How a marker's decision is shown and referred to here, given .NET's prefixes ({ own, aliases }): { label, ref, open },
// or null for a bare or plain-number marker or before .NET told the prefixes. A marker with a prefix of this folder in a
// note of a clashing folder shows as that prefix's alias; decisions with the own current prefix show as the plain number.
function markerReference(found, prefixes) {
  if (found.prefix === null || found.number === null || prefixes === null) {
    return null;
  }
  const key = prefixes.aliases.get(found.prefix) || found.prefix;
  const ref = key === prefixes.own ? String(found.number) : label(key, found.number);
  return { label: ref, ref, open: found.open };
}

// The Copy reference button after a marker (copyButtonAttrs); a click copies the reference and changes no text.
function copyWidget(editor, shown) {
  return () => {
    const attrs = copyButtonAttrs(shown.label, shown.ref, shown.open);
    const button = document.createElement("button");
    button.type = "button";
    button.className = attrs.class;
    button.setAttribute("aria-label", attrs["aria-label"]);
    button.title = attrs.title;
    button.contentEditable = "false";
    button.textContent = attrs.text;
    button.addEventListener("mousedown", event => event.preventDefault());
    button.addEventListener("click", event => {
      event.preventDefault();
      copyText(attrs.copy, { writeText: clipboardWrite(), execCopy: copyThroughSelection }).then(result => {
        button.textContent = result;
        if (result === "Copied") {
          editor.dotnet.invokeMethodAsync("OnCopiedDecision", shown.ref).catch(() => {});
        }
      });
    });
    button.addEventListener("mouseleave", () => {
      button.textContent = attrs.text;
    });
    return button;
  };
}

// The reference decorations of doc (every #!d<ref> that titles knows, outside code) and, with prefixes, the Copy
// reference widget after every prefixed marker (editor null: the widgets' specs only, for the tests).
function referenceDecorations(doc, titles, prefixes, editor) {
  const decorations = [];
  doc.descendants((node, pos) => {
    if (node.type.spec.code) {
      return false;
    }
    if (!node.isTextblock) {
      return true;
    }
    const own = paragraphMarker(node);
    const shown = own !== null ? markerReference(own, prefixes) : null;
    if (shown !== null) {
      const at = pos + 1 + own.end;
      decorations.push(Decoration.widget(at, editor !== null ? copyWidget(editor, shown) : () => null,
        { side: 1, ignoreSelection: true, stopEvent: () => true, key: "decision-copy-" + (shown.open ? "open-" : "") + shown.ref, decisionCopy: shown }));
    }
    if (titles.size === 0) {
      return false;
    }
    const { text, code } = positionText(node);
    let i = 0;
    while (i < text.length) {
      const run = code.find(([from, to]) => i >= from && i < to);
      if (run) {
        i = run[1];
        continue;
      }
      if (text[i] === "#" && referenceMayStart(text, i)) {
        const ref = referenceAt(text, i);
        if (ref !== null) {
          if (titles.has(ref.ref)) {
            const title = titles.get(ref.ref);
            const attrs = typeof title === "string"
              ? { class: "decision-ref", role: "link", title, "data-decision": ref.ref }
              : { class: "decision-ref-unknown", title: "No decision #!d" + ref.ref + "." };
            decorations.push(Decoration.inline(pos + 1 + i, pos + 1 + ref.end, attrs));
          }
          i = ref.end;
          continue;
        }
      }
      i++;
    }
    return false;
  });
  return decorations;
}

// References drawn from the titles .NET looked up and the Copy reference widgets (no text change), the class that gives
// an option's pros and cons their sign (job 1110), and the flash on the paragraph a jump landed on.
function decisionPlugin(editor) {
  const build = (doc, flash) => {
    const decorations = referenceDecorations(doc, editor.decisionTitles, editor.decisionPrefixes, editor);
    for (const { pos, node } of optionPoints(doc)) {
      decorations.push(Decoration.node(pos, pos + node.nodeSize, { class: "option-point" }));
    }
    if (flash !== null) {
      const node = doc.nodeAt(flash);
      if (node) {
        decorations.push(Decoration.node(flash, flash + node.nodeSize, { class: "decision-flash" }));
      }
    }
    return { set: DecorationSet.create(doc, decorations), flash };
  };
  return new Plugin({
    key: decisionKey,
    state: {
      init(config, state) { return build(state.doc, null); },
      apply(tr, value, oldState, newState) {
        const meta = tr.getMeta(decisionKey);
        if (meta !== undefined) {
          return build(newState.doc, typeof meta.flash === "number" ? meta.flash : (tr.docChanged ? null : value.flash));
        }
        return tr.docChanged ? build(newState.doc, null) : value;
      },
    },
    props: {
      decorations(state) { return decisionKey.getState(state).set; },
    },
  });
}

// Job 689: a Copy button after every inline code span outside code blocks. A span is one maximal run of adjacent text
// with the code mark in one textblock, whatever other marks it carries. The button is a widget decoration (it is
// never part of the document), copies the span's text through copyText and is hidden by CSS until the pointer is over
// the span or the button, the caret is strictly inside the span, or the button has focus. Tab with the caret strictly
// inside a span moves focus to its button (inlineCodeTab, in front of the outline keys and editorKeys).
const inlineCodeCopyKey = new PluginKey("inlineCodeCopy");
const InlineCodeCopyAttrs = Object.freeze({
  type: "button", class: "inline-code-copy", "aria-label": "Copy code", title: "Copy", contentEditable: "false",
  text: "Copy",
});
const InlineCodeCopySpec = Object.freeze({ side: 1, ignoreSelection: true });
// The widget position (getPos) of every drawn inline code Copy button.
const inlineCodeCopyPos = new WeakMap();

function isCodeText(node) {
  return node !== null && node !== undefined && node.isText && node.marks.some(mark => mark.type === schema.marks.code);
}

// The inline code spans of a textblock whose content starts at start: [{ from, to, text, offset }], offset being the
// span's end in the textblock's text (where its widget goes).
function textblockSpans(node, start) {
  const spans = [];
  let span = null;
  node.forEach((child, offset) => {
    if (!isCodeText(child)) {
      span = null;
      return;
    }
    if (span === null) {
      span = { from: start + offset, to: start + offset, text: "", offset };
      spans.push(span);
    }
    span.text += child.text;
    span.to = start + offset + child.nodeSize;
    span.offset = offset + child.nodeSize;
  });
  return spans;
}

// Every inline code span of doc outside code blocks, in document order.
function inlineCodeSpans(doc) {
  const spans = [];
  doc.descendants((node, pos) => {
    if (node.type.spec.code) {
      return false;
    }
    if (!node.isTextblock) {
      return true;
    }
    spans.push(...textblockSpans(node, pos + 1));
    return false;
  });
  return spans;
}

// The span the collapsed caret is strictly inside (code-marked text on both sides of it), or null.
function caretCodeSpan(state) {
  const selection = state.selection;
  if (!(selection instanceof TextSelection) || !selection.empty) {
    return null;
  }
  const $pos = selection.$from;
  if (!isCodeText($pos.nodeBefore) || !isCodeText($pos.nodeAfter)) {
    return null;
  }
  return textblockSpans($pos.parent, $pos.start()).find(s => s.from < selection.from && selection.from < s.to) || null;
}

// Tab with the caret strictly inside an inline code span: handled, and with a view the span's Copy button takes the
// focus. The document and the selection stay as they are. Anywhere else the key goes on to the next binding.
function inlineCodeTab(state, dispatch, view) {
  const span = caretCodeSpan(state);
  if (span === null) {
    return false;
  }
  if (dispatch && view) {
    const button = inlineCodeCopyButton(view, span.to);
    if (button !== null) {
      button.focus();
    }
  }
  return true;
}

function widgetPos(button) {
  const getPos = inlineCodeCopyPos.get(button);
  try {
    return typeof getPos === "function" ? getPos() : undefined;
  } catch {
    return undefined;
  }
}

function inlineCodeCopyButton(view, end) {
  for (const button of view.dom.querySelectorAll("button.inline-code-copy")) {
    if (widgetPos(button) === end) {
      return button;
    }
  }
  return null;
}

// The Copy button widget: a click, Enter or Space copies the span's current text (a value, never markup) and changes
// only the button's label; Tab, Shift-Tab and Escape give the focus back to the editor with its selection, and Escape
// stops here, so focus mode's Escape does not run.
function inlineCodeCopyWidget(view, getPos) {
  const attrs = InlineCodeCopyAttrs;
  const button = document.createElement("button");
  button.type = attrs.type;
  button.className = attrs.class;
  button.setAttribute("aria-label", attrs["aria-label"]);
  button.title = attrs.title;
  button.contentEditable = attrs.contentEditable;
  button.textContent = attrs.text;
  inlineCodeCopyPos.set(button, getPos);
  const reset = () => {
    button.textContent = attrs.text;
  };
  const copy = () => {
    const end = widgetPos(button);
    const span = inlineCodeCopyKey.getState(view.state).spans.find(s => s.to === end);
    if (!span) {
      return;
    }
    copyText(span.text, { writeText: clipboardWrite(), execCopy: copyThroughSelection }).then(label => {
      button.textContent = label;
    });
  };
  button.addEventListener("mousedown", event => event.preventDefault());
  button.addEventListener("click", event => {
    event.preventDefault();
    copy();
  });
  button.addEventListener("keydown", event => {
    if (event.key === "Enter" || event.key === " ") {
      event.preventDefault();
      event.stopPropagation();
      copy();
    } else if (event.key === "Tab" || event.key === "Escape" || event.key === "Esc") {
      event.preventDefault();
      event.stopPropagation();
      view.focus();
    }
  });
  button.addEventListener("mouseleave", reset);
  button.addEventListener("blur", reset);
  return button;
}

// The plugin state of doc: the spans and their widgets.
function inlineCodeCopyState(doc) {
  const spans = inlineCodeSpans(doc);
  // A key per span (its index and text), so ProseMirror reuses a button only for the same span.
  const decorations = spans.map((span, index) => Decoration.widget(span.to, inlineCodeCopyWidget,
    { ...InlineCodeCopySpec, stopEvent: () => true, key: "inline-code-copy:" + index + ":" + span.text }));
  return { spans, set: DecorationSet.create(doc, decorations) };
}

// The span end under a mouseover target (inside a code element of the editor, outside code blocks), or null.
function hoveredSpanEnd(view, target) {
  const code = target && typeof target.closest === "function" ? target.closest("code") : null;
  if (code === null || !view.dom.contains(code) || code.closest("pre") !== null) {
    return null;
  }
  try {
    const pos = view.posAtDOM(code, 0);
    const span = inlineCodeCopyKey.getState(view.state).spans.find(s => s.from <= pos && pos < s.to);
    return span ? span.to : null;
  } catch {
    return null;
  }
}

function inlineCodeCopyPlugin() {
  let hover = null;
  // Class "shown" on the buttons of the hovered span and the span holding the caret (only the buttons' DOM changes).
  const show = view => {
    const caret = caretCodeSpan(view.state);
    for (const button of view.dom.querySelectorAll("button.inline-code-copy")) {
      const end = widgetPos(button);
      button.classList.toggle("shown", end !== undefined && ((caret !== null && caret.to === end) || hover === end));
    }
  };
  return new Plugin({
    key: inlineCodeCopyKey,
    state: {
      init(config, state) { return inlineCodeCopyState(state.doc); },
      apply(tr, value, oldState, newState) { return tr.docChanged ? inlineCodeCopyState(newState.doc) : value; },
    },
    props: {
      decorations(state) { return inlineCodeCopyKey.getState(state).set; },
      handleDOMEvents: {
        mouseover(view, event) {
          const end = hoveredSpanEnd(view, event.target);
          if (end !== hover) {
            hover = end;
            show(view);
          }
          return false;
        },
        mouseleave(view) {
          if (hover !== null) {
            hover = null;
            show(view);
          }
          return false;
        },
      },
    },
    view(view) {
      show(view);
      return {
        update(next, prev) {
          if (next.state.doc !== prev.doc) {
            hover = null;
          }
          show(next);
        },
      };
    },
  });
}

// Job 380: the glossary decorations of doc: every known term outside code blocks and code marks, as an inline
// span.glossary-term with its meanings as the native title. Code-marked runs become U+FFFC before matching, so a term
// never matches into or out of one.
const glossaryKey = new PluginKey("glossary");

function glossaryDecorations(doc, glossary) {
  const decorations = [];
  if (glossary === null || glossary.terms.length === 0) {
    return decorations;
  }
  doc.descendants((node, pos) => {
    if (node.type.spec.code) {
      return false;
    }
    if (!node.isTextblock) {
      return true;
    }
    const { text, code } = positionText(node);
    let plain = text;
    for (const [from, to] of code) {
      plain = plain.slice(0, from) + "￼".repeat(to - from) + plain.slice(to);
    }
    for (const [from, to, index] of matchTerms(plain, glossary.buckets)) {
      decorations.push(Decoration.inline(pos + 1 + from, pos + 1 + to,
        { class: "glossary-term", title: glossary.terms[index].title }));
    }
    return false;
  });
  return decorations;
}

function glossaryState(terms) {
  return terms === null ? null : { terms, buckets: bucketTerms(terms) };
}

// Draws the glossary terms .NET sent (setGlossary); a meta transaction only, so no text, dirty state or undo changes.
function glossaryPlugin(editor) {
  const build = doc => DecorationSet.create(doc, glossaryDecorations(doc, editor.glossary));
  return new Plugin({
    key: glossaryKey,
    state: {
      init(config, state) { return build(state.doc); },
      apply(tr, value, oldState, newState) {
        if (tr.getMeta(glossaryKey) !== undefined || tr.docChanged) {
          return build(newState.doc);
        }
        return value;
      },
    },
    props: {
      decorations(state) { return glossaryKey.getState(state); },
    },
  });
}

// Job 1012: the work item references of doc while the hover is on (items not null): every #<n> and AB#<n> outside code
// blocks and code marks (workitems.js), as an inline span.work-item with data-item="<n>", and once .NET sent a tip
// for <n> its text as the native title (class grey too for a failed lookup). Code-marked runs and non-text nodes (tag,
// link and mention chips) become U+FFFC and a hard break a line break, so a reference never matches into one.
const workItemKey = new PluginKey("workItems");

function workItemText(node) {
  let text = "";
  node.forEach(child => {
    if (child.isText) {
      text += child.marks.some(mark => mark.type.name === "code") ? "\uFFFC".repeat(child.text.length) : child.text;
    } else {
      text += child.type.name === "hard_break" ? "\n" : "\uFFFC";
    }
  });
  return text;
}

function workItemDecorations(doc, items) {
  const decorations = [];
  if (items === null) {
    return decorations;
  }
  doc.descendants((node, pos) => {
    if (node.type.spec.code) {
      return false;
    }
    if (!node.isTextblock) {
      return true;
    }
    for (const { from, to, item } of findWorkItems(workItemText(node))) {
      const tip = items.tips.get(item);
      const attrs = { class: tip !== undefined && tip.failed ? "work-item grey" : "work-item", "data-item": String(item) };
      if (tip !== undefined) {
        attrs.title = tip.text;
      }
      decorations.push(Decoration.inline(pos + 1 + from, pos + 1 + to, attrs));
    }
    return false;
  });
  return decorations;
}

// The span.work-item under a mouseover target inside the editor, as { span, key } (key: its place and number, so the
// same reference keeps one key while its decoration is redrawn), or null.
function hoveredWorkItem(view, target) {
  const span = target && typeof target.closest === "function" ? target.closest("span.work-item") : null;
  if (span === null || !view.dom.contains(span)) {
    return null;
  }
  const item = Number(span.getAttribute("data-item"));
  try {
    return { item, key: view.posAtDOM(span, 0) + ":" + item };
  } catch {
    return null;
  }
}

// Draws the references while editor.workItems is set (setWorkItemHover) and reports a hover on one to .NET once per
// entry (OnWorkItemHover); tips come back through setWorkItemTip. Meta transactions only: no text, dirty or undo change.
function workItemPlugin(editor) {
  const build = doc => DecorationSet.create(doc, workItemDecorations(doc, editor.workItems));
  let hovered = null;
  return new Plugin({
    key: workItemKey,
    state: {
      init(config, state) { return build(state.doc); },
      apply(tr, value, oldState, newState) {
        if (tr.getMeta(workItemKey) !== undefined || tr.docChanged) {
          return build(newState.doc);
        }
        return value;
      },
    },
    props: {
      decorations(state) { return workItemKey.getState(state); },
      handleDOMEvents: {
        mouseover(view, event) {
          const found = editor.workItems === null ? null : hoveredWorkItem(view, event.target);
          const key = found === null ? null : found.key;
          if (key !== hovered) {
            hovered = key;
            if (found !== null && editor.dotnet) {
              editor.dotnet.invokeMethodAsync("OnWorkItemHover", found.item).catch(() => {});
            }
          }
          return false;
        },
        mouseleave() {
          hovered = null;
          return false;
        },
      },
    },
  });
}

// The picker (job 349): the #!d text the cursor ends, as { from, to, query } in document positions, or null (a
// selection, code, or no #!d). The rules are decisions.js's pickerQuery on the text block before the cursor.
function pickerRange(state) {
  const { selection } = state;
  if (!selection.empty) {
    return null;
  }
  const $pos = selection.$from;
  const parent = $pos.parent;
  if (!parent.isTextblock || parent.type.spec.code) {
    return null;
  }
  const { text, code } = positionText(parent);
  const offset = $pos.parentOffset;
  const before = text.slice(0, offset);
  const query = pickerQuery(before, before.length);
  if (query === null) {
    return null;
  }
  const from = offset - query.length - Token.length;
  if (code.some(([start, end]) => from < end && offset > start)) {
    return null;
  }
  const blockStart = $pos.start();
  return { from: blockStart + from, to: blockStart + offset, query };
}

// Puts a drawn picker 4px below the caret (at: its coordsAtPos) and, job 1076, between the side edges of the middle
// column, which cuts off what is past them. Its width is read at left 0, so its old place doesn't narrow it.
function placePicker(popup, at) {
  const box = popup.offsetParent ? popup.offsetParent.getBoundingClientRect() : { left: 0, top: 0 };
  popup.style.top = (at.bottom - box.top + 4) + "px";
  popup.style.left = "0";
  const region = regionOf(popup);
  let inner = null;
  if (region !== null) {
    popup.style.maxWidth = `min(32em, ${region.clientWidth}px)`;
    inner = { left: region.getBoundingClientRect().left + region.clientLeft, width: region.clientWidth };
  }
  popup.style.left = pickerLeft(at.left, popup.getBoundingClientRect().width, box.left, inner) + "px";
}

// The picker popup: opens while the cursor ends a #!d text, asks .NET for the matching decisions (DecisionPicks), draws
// pickerRows and handles keys through pickerKey; Esc closes it until the cursor leaves that #!d, a blur closes it.
function decisionPicker(editor) {
  let popup = null;
  let open = null;
  let closedAt = null;
  let asked = 0;
  const close = () => {
    open = null;
    if (popup !== null) {
      popup.remove();
      popup = null;
    }
  };
  const draw = view => {
    if (open === null) {
      return;
    }
    if (popup === null) {
      const attrs = pickerAttrs();
      popup = document.createElement("ul");
      popup.className = attrs.class;
      popup.setAttribute("role", attrs.role);
      popup.setAttribute("aria-label", "Decisions");
      popup.addEventListener("mousedown", event => event.preventDefault());
      (view.dom.parentNode || document.body).appendChild(popup);
    }
    popup.textContent = "";
    open.rows.forEach((row, i) => {
      const item = document.createElement("li");
      item.setAttribute("role", "option");
      item.setAttribute("aria-selected", i === open.selected ? "true" : "false");
      item.className = row.selectable ? (i === open.selected ? "selected" : "") : "decision-picker-none";
      if (!row.selectable) {
        item.setAttribute("aria-disabled", "true");
      }
      item.textContent = row.text;
      item.addEventListener("click", () => {
        if (open !== null) {
          open.selected = i;
          act(view, "Enter");
        }
      });
      popup.appendChild(item);
    });
    placePicker(popup, view.coordsAtPos(open.from));
  };
  const act = (view, key) => {
    const result = pickerKey(open, key);
    switch (result.action) {
      case "move":
        open.selected = result.selected;
        draw(view);
        return true;
      case "insert":
        close();
        view.dispatch(view.state.tr.insertText(result.insert, result.from, result.to).scrollIntoView());
        return true;
      case "none":
        return true;
      case "close":
        closedAt = open.from;
        close();
        return key !== " " && key !== "Space";
      default:
        return false;
    }
  };
  const refresh = view => {
    const range = view.hasFocus() ? pickerRange(view.state) : null;
    if (range === null || range.from === closedAt) {
      if (range === null) {
        closedAt = null;
      }
      close();
      return;
    }
    const ask = ++asked;
    const keep = open !== null && open.from === range.from ? open : null;
    open = { rows: keep ? keep.rows : [], selected: keep ? keep.selected : 0, from: range.from, to: range.to };
    editor.dotnet.invokeMethodAsync("DecisionPicks", range.query).then(json => {
      if (ask !== asked || open === null) {
        return;
      }
      let picks = [];
      try {
        picks = JSON.parse(String(json));
      } catch {
        picks = [];
      }
      open.rows = pickerRows(picks, range.query);
      open.selected = Math.min(open.selected, open.rows.length - 1);
      draw(view);
    }).catch(() => {});
  };
  return new Plugin({
    view(view) {
      return {
        update(view, prev) {
          if (!prev || !view.state.doc.eq(prev.doc) || !view.state.selection.eq(prev.selection)) {
            refresh(view);
          }
        },
        destroy() {
          close();
        },
      };
    },
    props: {
      handleKeyDown(view, event) {
        if (open === null || open.rows.length === 0) {
          return false;
        }
        const key = event.key === "Esc" ? "Escape" : event.key;
        if (event.ctrlKey || event.metaKey || event.altKey) {
          return false;
        }
        const handled = act(view, key);
        if (handled) {
          event.preventDefault();
          if (escapeUsed(view.state, key, true)) {
            event.stopPropagation();
          }
        }
        return handled;
      },
      handleDOMEvents: {
        blur() {
          close();
          return false;
        },
      },
    },
  });
}

// Job 599: the move marker the cursor is typing, as { from, to, query } in document positions (from..to: the query
// after "[=>"), or null: only in the first paragraph of an open local task item (- LATER / - NOW), never in code.
function moveRange(state) {
  const { selection } = state;
  if (!selection.empty) {
    return null;
  }
  const $pos = selection.$from;
  const parent = $pos.parent;
  if (!parent.isTextblock || parent.type.spec.code || $pos.depth < 2) {
    return null;
  }
  const item = $pos.node($pos.depth - 1);
  if (item.type !== schema.nodes.list_item || item.attrs.checked !== false || item.attrs.kind !== "local"
    || $pos.index($pos.depth - 1) !== 0) {
    return null;
  }
  const { text, code } = positionText(parent);
  const offset = $pos.parentOffset;
  const found = moveQuery(text.slice(0, offset), offset);
  if (found === null || code.some(([start, end]) => found.start < end && offset > start)) {
    return null;
  }
  const blockStart = $pos.start();
  return { from: blockStart + offset - found.query.length, to: blockStart + offset, query: found.query };
}

// Job 599: the move picker popup: opens while the cursor types a [=> marker in an open local task item, asks .NET for
// the targets (MoveTargets), draws moveRows and handles keys through moveKey; Esc closes it until the cursor leaves
// that marker, a blur closes it.
function todoMovePicker(editor) {
  let popup = null;
  let open = null;
  let closedAt = null;
  let asked = 0;
  const close = () => {
    open = null;
    if (popup !== null) {
      popup.remove();
      popup = null;
    }
  };
  const draw = view => {
    if (open === null) {
      return;
    }
    if (popup === null) {
      const attrs = moveAttrs();
      popup = document.createElement("ul");
      popup.className = attrs.class;
      popup.setAttribute("role", attrs.role);
      popup.setAttribute("aria-label", attrs.label);
      popup.addEventListener("mousedown", event => event.preventDefault());
      (view.dom.parentNode || document.body).appendChild(popup);
    }
    popup.textContent = "";
    open.rows.forEach((row, i) => {
      const item = document.createElement("li");
      item.setAttribute("role", "option");
      item.setAttribute("aria-selected", i === open.selected ? "true" : "false");
      item.className = row.selectable ? (i === open.selected ? "selected" : "") : "todo-move-picker-none";
      if (!row.selectable) {
        item.setAttribute("aria-disabled", "true");
      }
      item.textContent = row.text;
      item.title = row.text;
      item.addEventListener("click", () => {
        if (open !== null) {
          open.selected = i;
          act(view, "Enter");
        }
      });
      popup.appendChild(item);
    });
    placePicker(popup, view.coordsAtPos(open.from));
  };
  const act = (view, key) => {
    const result = moveKey(open, key);
    switch (result.action) {
      case "move":
        open.selected = result.selected;
        draw(view);
        return true;
      case "insert":
        close();
        // Its own undo step, also for names with spaces.
        view.dispatch(closeHistory(view.state.tr.insertText(result.insert, result.from, result.to)).scrollIntoView());
        view.dispatch(closeHistory(view.state.tr));
        return true;
      case "none":
        return true;
      case "close":
        closedAt = open.from;
        close();
        return true;
      default:
        return false;
    }
  };
  const refresh = view => {
    const range = view.hasFocus() ? moveRange(view.state) : null;
    if (range === null || range.from === closedAt) {
      if (range === null) {
        closedAt = null;
      }
      close();
      return;
    }
    const ask = ++asked;
    const keep = open !== null && open.from === range.from ? open : null;
    open = { rows: keep ? keep.rows : [], selected: keep ? keep.selected : 0, from: range.from, to: range.to };
    editor.dotnet.invokeMethodAsync("MoveTargets", range.query).then(json => {
      if (ask !== asked || open === null) {
        return;
      }
      let targets = [];
      try {
        targets = JSON.parse(String(json));
      } catch {
        targets = [];
      }
      open.rows = moveRows(targets, range.query);
      open.selected = Math.max(0, Math.min(open.selected, open.rows.length - 1));
      draw(view);
    }).catch(() => {});
  };
  return new Plugin({
    view() {
      return {
        update(view, prev) {
          if (!prev || !view.state.doc.eq(prev.doc) || !view.state.selection.eq(prev.selection)) {
            refresh(view);
          }
        },
        destroy() {
          close();
        },
      };
    },
    props: {
      handleKeyDown(view, event) {
        if (open === null || open.rows.length === 0) {
          return false;
        }
        const key = event.key === "Esc" ? "Escape" : event.key;
        if (event.ctrlKey || event.metaKey || event.altKey) {
          return false;
        }
        const handled = act(view, key);
        if (handled) {
          event.preventDefault();
          if (escapeUsed(view.state, key, true)) {
            event.stopPropagation();
          }
        }
        return handled;
      },
      handleDOMEvents: {
        blur() {
          close();
          return false;
        },
      },
    },
  });
}

// Job 957: the [[ link the cursor is typing, as { from, to, query } in document positions (from..to: the "[[" and the
// query after it), or null: a selection, a code block, code, or no "[[" (notelinkpicker.js's noteLinkQuery).
function noteLinkRange(state) {
  const { selection } = state;
  if (!selection.empty) {
    return null;
  }
  const $pos = selection.$from;
  const parent = $pos.parent;
  if (!parent.isTextblock || parent.type.spec.code) {
    return null;
  }
  const { text, code } = positionText(parent);
  const offset = $pos.parentOffset;
  const found = noteLinkQuery(text.slice(0, offset), offset);
  if (found === null || code.some(([start, end]) => found.start < end && offset > start)) {
    return null;
  }
  const blockStart = $pos.start();
  return { from: blockStart + found.start, to: blockStart + offset, query: found.query };
}

// Job 957: the note link picker popup: opens while the cursor types a [[ link, asks .NET for the matching note names
// (NoteLinkPicks), draws noteLinkRows and handles keys through noteLinkKey; a pick puts a noteLink node with the
// escaped name in place of the typed "[[<query>". Esc closes it until the cursor leaves that "[[", a blur closes it.
// Names go in as textContent only.
function noteLinkPicker(editor) {
  let popup = null;
  let open = null;
  let closedAt = null;
  let asked = 0;
  const close = () => {
    open = null;
    if (popup !== null) {
      popup.remove();
      popup = null;
    }
  };
  const draw = view => {
    if (open === null) {
      return;
    }
    const attrs = noteLinkAttrs();
    if (popup === null) {
      popup = document.createElement("ul");
      popup.className = attrs.class;
      popup.setAttribute("role", attrs.role);
      popup.setAttribute("aria-label", attrs.label);
      popup.addEventListener("mousedown", event => event.preventDefault());
      (view.dom.parentNode || document.body).appendChild(popup);
    }
    popup.textContent = "";
    open.rows.forEach((row, i) => {
      const item = document.createElement("li");
      item.setAttribute("role", "option");
      item.setAttribute("aria-selected", i === open.selected ? "true" : "false");
      item.className = row.selectable ? (i === open.selected ? "selected" : "") : attrs.none;
      if (!row.selectable) {
        item.setAttribute("aria-disabled", "true");
      }
      item.textContent = row.text;
      item.title = row.text;
      item.addEventListener("click", () => {
        if (open !== null) {
          open.selected = i;
          act(view, "Enter");
        }
      });
      popup.appendChild(item);
    });
    placePicker(popup, view.coordsAtPos(open.from));
  };
  const act = (view, key) => {
    const result = noteLinkKey(open, key);
    switch (result.action) {
      case "move":
        open.selected = result.selected;
        draw(view);
        return true;
      case "insert": {
        close();
        const node = schema.nodes.noteLink.create({ raw: result.raw, target: result.target });
        // Its own undo step.
        view.dispatch(closeHistory(view.state.tr.replaceWith(result.from, result.to, node)).scrollIntoView());
        view.dispatch(closeHistory(view.state.tr));
        return true;
      }
      case "none":
        return true;
      case "close":
        closedAt = open.from;
        close();
        return true;
      default:
        return false;
    }
  };
  const refresh = view => {
    const range = view.hasFocus() ? noteLinkRange(view.state) : null;
    if (range === null || range.from === closedAt) {
      if (range === null) {
        closedAt = null;
      }
      close();
      return;
    }
    const ask = ++asked;
    const keep = open !== null && open.from === range.from ? open : null;
    open = { rows: keep ? keep.rows : [], selected: keep ? keep.selected : 0, from: range.from, to: range.to };
    editor.dotnet.invokeMethodAsync("NoteLinkPicks", range.query).then(json => {
      if (ask !== asked || open === null) {
        return;
      }
      let names = [];
      try {
        names = JSON.parse(String(json));
      } catch {
        names = [];
      }
      open.rows = noteLinkRows(names);
      open.selected = Math.max(0, Math.min(open.selected, open.rows.length - 1));
      draw(view);
    }).catch(() => {});
  };
  return new Plugin({
    view() {
      return {
        update(view, prev) {
          if (!prev || !view.state.doc.eq(prev.doc) || !view.state.selection.eq(prev.selection)) {
            refresh(view);
          }
        },
        destroy() {
          close();
        },
      };
    },
    props: {
      handleKeyDown(view, event) {
        if (open === null || open.rows.length === 0) {
          return false;
        }
        const key = event.key === "Esc" ? "Escape" : event.key;
        if (event.ctrlKey || event.metaKey || event.altKey) {
          return false;
        }
        const handled = act(view, key);
        if (handled) {
          event.preventDefault();
          if (escapeUsed(view.state, key, true)) {
            event.stopPropagation();
          }
        }
        return handled;
      },
      handleDOMEvents: {
        blur() {
          close();
          return false;
        },
      },
    },
  });
}

/**
 * Test hook (job 957), DOM-free: the noteLink nodes the editor reads in markdown, in document order (repeats too), as
 * JSON [{ raw, target }], and whether the markdown serializes back byte for byte.
 */
export function noteLinkTargetsJson(markdown) {
  const doc = parse(String(markdown));
  const links = [];
  doc.descendants(node => {
    if (node.type === schema.nodes.noteLink) {
      links.push({ raw: node.attrs.raw, target: node.attrs.target });
    }
    return true;
  });
  return JSON.stringify({ links, lossless: serialize(doc) === String(markdown) });
}

/**
 * Test hook (job 957), DOM-free: text as one paragraph with the cursor at pos (an offset in text), and name picked from
 * the note link picker there, as JSON { from, to, raw, target, markdown } (from..to: the text offsets of the replaced
 * "[[<query>", markdown: the paragraph after the pick, serialized), or null when no picker opens there.
 */
export function noteLinkPickJson(text, pos, name) {
  let state = EditorState.create({ doc: parse(String(text)) });
  const paragraph = state.doc.firstChild;
  if (paragraph === null || !paragraph.isTextblock) {
    return JSON.stringify(null);
  }
  const at = Math.max(0, Math.min(Number(pos) || 0, paragraph.content.size));
  state = state.apply(state.tr.setSelection(TextSelection.create(state.doc, 1 + at)));
  const range = noteLinkRange(state);
  if (range === null) {
    return JSON.stringify(null);
  }
  const rows = noteLinkRows([String(name)]);
  const result = noteLinkKey({ rows, selected: 0, from: range.from, to: range.to }, "Enter");
  if (result.action !== "insert") {
    return JSON.stringify(null);
  }
  const node = schema.nodes.noteLink.create({ raw: result.raw, target: result.target });
  const edited = serialize(state.apply(state.tr.replaceWith(result.from, result.to, node)).doc);
  return JSON.stringify({ from: range.from - 1, to: range.to - 1, raw: result.raw, target: result.target, markdown: edited });
}

/**
 * Test hook (job 599), DOM-free: markdown opened as a body, the cursor put at the end of the text "at" (its first
 * occurrence), as JSON: the move range there ({ from, to, query } or null), and after key (Enter or Tab) with the
 * targets (an array of names) picked by moveKey: the markdown and the markdown after one undo.
 */
export function todoMoveJson(markdown, at, targetsJson, key) {
  let state = EditorState.create({ doc: parse(String(markdown)), plugins: [history()] });
  let cursor = -1;
  state.doc.descendants((node, pos) => {
    if (cursor < 0 && node.isText) {
      const i = node.text.indexOf(String(at));
      if (i >= 0) {
        cursor = pos + i + String(at).length;
      }
    }
    return cursor < 0;
  });
  if (cursor < 0) {
    return JSON.stringify(null);
  }
  state = state.apply(state.tr.setSelection(TextSelection.create(state.doc, cursor)));
  const range = moveRange(state);
  if (range === null || key === undefined || key === null) {
    return JSON.stringify({ range, markdown: serialize(state.doc), undo: null });
  }
  const rows = moveRows(JSON.parse(String(targetsJson)), range.query);
  const result = moveKey({ rows, selected: 0, from: range.from, to: range.to }, String(key));
  if (result.action !== "insert") {
    return JSON.stringify({ range, markdown: serialize(state.doc), undo: null });
  }
  state = state.apply(closeHistory(state.tr.insertText(result.insert, result.from, result.to)));
  const edited = serialize(state.doc);
  let undone = edited;
  undo(state, t => { undone = serialize(state.apply(t).doc); });
  return JSON.stringify({ range, markdown: edited, undo: undone });
}

/**
 * Job 599: removes the lines a save moved (movesJson { lines: [[index, line]...] }, see todomove.js applyTodoMovesText)
 * from the live editor in one transaction, out of the undo history and without OnChanged; then marks the editor clean
 * when its text equals saved and returns whether it did; an edit typed during the save keeps it dirty. False, changing
 * nothing, without an editor or for malformed moves.
 */
export function applyTodoMoves(element, movesJson, saved) {
  const editor = editors.get(element);
  if (!editor || readMoves(movesJson) === null) {
    return false;
  }
  const view = editor.view;
  const body = bodyMarkdown(editor, view.state.doc);
  const full = noteText(editor, body);
  const moved = applyTodoMovesText(full, movesJson);
  const prefix = full.length - body.length;
  if (moved === null || moved.slice(0, prefix) !== full.slice(0, prefix)) {
    return false;
  }
  const tr = decisionEditTransaction(view.state, moved.slice(prefix), doc => bodyMarkdown(editor, doc));
  if (tr.docChanged) {
    view.dispatch(tr);
  }
  if (typeof saved === "string" && markCleanIf(element, saved)) {
    return true;
  }
  reportDirty(editor);
  return false;
}

// True when the document or the attribute block changed since the editor was opened or last marked clean.
function editorDirty(editor) {
  return editor.attrs !== editor.cleanAttrs || !editor.view.state.doc.eq(editor.clean);
}

// The editor's whole text: the hidden head, the attribute block as kept, then the document.
function editorMarkdown(editor) {
  return noteText(editor, bodyMarkdown(editor, editor.view.state.doc));
}

// The whole text: the hidden head, the attribute block, then body. An attribute block that ends the file without a
// newline gets a blank line first, as the head does (job 1102), so the body never runs into its last value.
function noteText(editor, body) {
  return joinTitle(editor.head, joinTitle(editor.attrs, body));
}

// The body of the editor's text for doc: an outline note's empty bullet is no text (job 584).
function bodyMarkdown(editor, doc) {
  return editor.outline ? serializeOutline(doc) : serialize(doc);
}

// Job 584: what mount opens. With outline and a body isOutlineBody accepts, the note opens in outline mode (an empty
// body as one empty bullet); otherwise as prose, with nothing written.
function openedDoc(markdown, name, outline) {
  const { head, body: afterHead } = JSON.parse(splitTitle(markdown, name));
  const { attrs, body } = attributeSplit(afterHead);
  const outlined = outline === true && isOutlineBody(markdown, name);
  const doc = outlined && body.length === 0 ? emptyOutline() : parse(body);
  return { head, attrs, doc, outline: outlined };
}

// Tells .NET when the editor's dirty state flipped (never per keystroke); it only shows a marker there.
function reportDirty(editor) {
  const dirty = editorDirty(editor);
  if (dirty !== editor.dirty) {
    editor.dirty = dirty;
    editor.dotnet.invokeMethodAsync("OnDirty", dirty).catch(() => {});
  }
}

/**
 * True for the one key that opens a focused chip: Enter without Ctrl, Meta, Alt or Shift, and not an auto-repeat of a
 * held Enter (job 937), so a held Enter opens the chip once.
 */
export function opensChip(event) {
  return event.key === "Enter" && !event.repeat && !event.ctrlKey && !event.metaKey && !event.altKey && !event.shiftKey;
}

// True for a click with Cmd held on macOS, Ctrl elsewhere: a web link opens in the browser, anything else that opens in
// the app opens in the split view's other pane.
function opensOther(event) {
  return !!event && (onMac ? event.metaKey : event.ctrlKey) === true;
}

// Tells .NET to open a tag, note link or mention chip; true when node is one. Clicks and Enter share it.
// other (job 1144): the click held Cmd (Ctrl outside macOS), so the note or page belongs in the split view's other pane.
function openChip(node, dotnet, other) {
  if (node.type === schema.nodes.tag) {
    dotnet.invokeMethodAsync("OnTag", node.attrs.raw, other).catch(() => {});
    return true;
  }
  if (node.type === schema.nodes.noteLink) {
    dotnet.invokeMethodAsync("OnLink", node.attrs.raw, other).catch(() => {});
    return true;
  }
  if (node.type === schema.nodes.mention) {
    dotnet.invokeMethodAsync("OnPerson", node.attrs.raw, other).catch(() => {});
    return true;
  }
  return false;
}

// Job 644: Enter while a tag, note link or mention chip is node-selected (arrowed onto) opens it, as a click does. Any
// other selection is left to the next Enter binding. Runs in front of every other keymap, the outline keys included.
// Job 937: repeated (when given) tells whether the last keydown was an auto-repeat of a held Enter; such a repeat is
// still handled on a node-selected chip but opens nothing, so a held Enter opens the chip once.
function chipEnter(dotnet, repeated) {
  return (state, dispatch) => {
    const selection = state.selection;
    if (!(selection instanceof NodeSelection) || !isChip(selection.node)) {
      return false;
    }
    if (dispatch && !(repeated && repeated())) {
      openChip(selection.node, dotnet, false);
    }
    return true;
  };
}

// The page's key bindings, first to last (mount and the chipKeyJson hook share this order): chip Enter (and Delete on
// an image), Tab inside inline code (job 689), the outline keys in outline mode, the editor's own keys, baseKeymap.
// repeated (optional) tells chip Enter whether the last keydown was an auto-repeat (job 937).
function pageKeymaps(dotnet, outlined, images, repeated) {
  return [{ "Enter": chipEnter(dotnet, repeated), "Delete": imageDeleteKey(dotnet, images) }, { "Tab": inlineCodeTab },
    ...(outlined ? [outlineKeys()] : []), editorKeys(), baseKeymap];
}

// True for a tag, noteLink or mention node.
function isChip(node) {
  return node.type === schema.nodes.tag || node.type === schema.nodes.noteLink || node.type === schema.nodes.mention;
}

// The tag, noteLink or mention node a focused chip element stands for, or null.
function chipNode(view, target) {
  if (!target || !target.classList || !target.classList.contains("chip")) {
    return null;
  }
  try {
    const node = view.state.doc.nodeAt(view.posAtDOM(target, 0));
    return node && isChip(node) ? node : null;
  } catch {
    return null;
  }
}

/**
 * The doc an empty paragraph becomes when text is typed into it through the editor's input rules, as JSON in the
 * shape docJson gives. DOM-free: the rules run on an EditorState with no view.
 */
export function typedBlock(text) {
  return JSON.stringify(typedDoc(text).toJSON());
}

/** The markdown serialize writes for the doc typedBlock(text) builds. DOM-free. */
export function typedMarkdown(text) {
  return serialize(typedDoc(text));
}

function typedDoc(text) {
  const plugin = rules();
  const state = EditorState.create({ doc: schema.topNodeType.create(null, schema.nodes.paragraph.create()), plugins: [plugin] });
  return typeText(state, plugin, text).doc;
}

// Types text one character at a time through the input rules of plugin, as the view does; returns the new state.
// With appended, every change also runs the plugins' appendTransaction (the outline plugin).
function typeText(start, plugin, text, appended) {
  let state = start;
  const typing = {
    get state() { return state; },
    composing: false,
    dispatch(tr) { state = appended ? state.applyTransaction(tr).state : state.apply(tr); },
  };
  for (const ch of Array.from(String(text))) {
    const { from, to } = state.selection;
    if (!plugin.props.handleTextInput(typing, from, to, ch)) {
      typing.dispatch(state.tr.insertText(ch, from, to));
    }
  }
  return state;
}

const SelectionOpen = "\u27e6";
const SelectionClose = "\u27e7";

// The text position of the first marker in doc, or -1.
function markerPos(doc, marker) {
  let found = -1;
  doc.descendants((node, pos) => {
    if (found !== -1) {
      return false;
    }
    if (node.isText) {
      const at = node.text.indexOf(marker);
      if (at !== -1) {
        found = pos + at;
      }
    }
    return true;
  });
  return found;
}

// The state the test hooks start from: markdown parsed, the ⟦ ⟧ markers taken out and made the selection (a lone
// ⟦ is a caret), with the page editor's input rules, highlighting, history and keymaps.
function markedState(markdown, outline = false) {
  const plugin = rules(outline);
  let doc = parse(String(markdown));
  const close = markerPos(doc, SelectionClose);
  if (close !== -1) {
    doc = EditorState.create({ doc }).tr.delete(close, close + 1).doc;
  }
  const open = markerPos(doc, SelectionOpen);
  if (open === -1) {
    throw new Error("No \u27e6 marker in the markdown.");
  }
  doc = EditorState.create({ doc }).tr.delete(open, open + 1).doc;
  const head = close === -1 ? open : close - 1;
  const state = EditorState.create({
    doc,
    selection: TextSelection.create(doc, open, head),
    plugins: [
      plugin, codeHighlight(), history(), escapePlugin(),
      ...(outline ? [outlinePlugin(), keymap(outlineKeys())] : []),
      keymap(editorKeys()), keymap(baseKeymap),
    ],
  });
  return { state, plugin };
}

/**
 * Test hook: the markdown after running the editor's binding for key (editorKeys, then baseKeymap) on markdown with the
 * selection marked by ⟦ ⟧ (or a caret by a lone ⟦), then typing typed through the input rules. before, when given, is
 * typed through the input rules at the caret before the key runs. DOM-free.
 */
export function commandMarkdown(markdown, key, typed, before) {
  const marked = markedState(markdown);
  let state = before === undefined ? marked.state : typeText(marked.state, marked.plugin, before);
  const commands = [editorKeys()[key], baseKeymap[key]].filter(Boolean);
  if (commands.length === 0) {
    throw new Error("No binding for " + key + ".");
  }
  // As the page's keymaps: baseKeymap runs only when the editor's own binding does not handle the key.
  chainCommands(...commands)(state, tr => { state = state.apply(tr); });
  state = typeText(state, marked.plugin, typed === undefined ? "" : typed);
  return serialize(state.doc);
}

/**
 * Test hook (job 659): markdown with the ⟦ caret, then typed typed through the input rules, as JSON
 * { stopped, listOpen, inCode }: whether an Escape there stops at the editor (escapeUsed). A completion list counts as
 * open where the cursor ends a #!d text, a move marker or a typed [[ link (pickerRange, moveRange, noteLinkRange): the
 * page opens its list there, and
 * an open list always has a row (a no-match row at least). DOM-free.
 */
export function escapeStoppedJson(markdown, typed) {
  const marked = markedState(markdown);
  const state = typed === undefined ? marked.state : typeText(marked.state, marked.plugin, String(typed));
  const listOpen = pickerRange(state) !== null || moveRange(state) !== null || noteLinkRange(state) !== null;
  return JSON.stringify({ stopped: escapeUsed(state, "Escape", listOpen), listOpen, inCode: inCodeBlock(state) });
}

/**
 * Test hook (job 689): the inline code Copy widgets of markdown in document order, as JSON: one { text, offset, side,
 * ignoreSelection, attrs } per span, text being what the button copies, offset the widget's index in its textblock's
 * text, side and ignoreSelection from the widget's spec and attrs the button's attributes and label. DOM-free.
 */
export function inlineCodeCopiesJson(markdown) {
  const doc = parse(String(markdown));
  const { spans, set } = inlineCodeCopyState(doc);
  return JSON.stringify(set.find().map(decoration => {
    const span = spans.find(s => s.to === decoration.from);
    return {
      text: span.text, offset: doc.resolve(decoration.from).parentOffset, side: decoration.spec.side,
      ignoreSelection: decoration.spec.ignoreSelection, attrs: InlineCodeCopyAttrs,
    };
  }));
}

/**
 * Test hook (job 689): key (Tab or Shift-Tab) on markdown with the ⟦ ⟧ selection, run as the page's keymaps do (Tab
 * inside inline code first, then the outline keys when outline, editorKeys, baseKeymap). Returns JSON { handled, span
 * (the index of the inline code span whose Copy button takes the focus, or null), markdown (written as an outline note
 * is when outline), docChanges (transactions that changed the document), undoDepth }. DOM-free.
 */
export function inlineCodeTabJson(markdown, key, outline) {
  const outlined = outline === true;
  let state = markedState(markdown, outlined).state;
  let docChanges = 0;
  const dispatch = tr => {
    docChanges += tr.docChanged ? 1 : 0;
    state = state.applyTransaction(tr).state;
  };
  const name = String(key);
  const caret = caretCodeSpan(state);
  const ownTab = name === "Tab" && caret !== null;
  noteKey(state, name, dispatch);
  const commands = [name === "Tab" ? inlineCodeTab : null, ...(outlined ? [outlineKeys()[name]] : []),
    editorKeys()[name], baseKeymap[name]].filter(Boolean);
  const handled = commands.length > 0 && chainCommands(...commands)(state, dispatch);
  const span = ownTab ? inlineCodeSpans(state.doc).findIndex(s => s.to === caret.to) : null;
  return JSON.stringify({
    handled, span, markdown: outlined ? serializeOutline(state.doc) : serialize(state.doc), docChanges,
    undoDepth: undoDepth(state),
  });
}

/**
 * Test hook (job 447): the keys applied in order on one state (history and the Esc flag included) of markdown with the
 * ⟦ ⟧ selection. Returns { handled: [bool per key], markdown, undone } where undone is the markdown after a final Mod-z.
 * DOM-free.
 */
export function keySequenceMarkdown(markdown, keys) {
  let state = markedState(markdown).state;
  const dispatch = tr => { state = state.apply(tr); };
  const press = key => {
    noteKey(state, key, dispatch);
    const commands = [editorKeys()[key], baseKeymap[key]].filter(Boolean);
    return commands.length > 0 && chainCommands(...commands)(state, dispatch);
  };
  const handled = Array.from(keys, key => press(String(key)));
  const result = serialize(state.doc);
  press("Mod-z");
  return { handled, markdown: result, undone: serialize(state.doc) };
}

// The position of the first chip node at or after pos in doc (a test hook's ⟦ can't sit right before a chip: "⟦@[Ann]"
// is no mention), or -1.
function chipFrom(doc, pos) {
  let found = -1;
  doc.nodesBetween(pos, doc.content.size, (node, at) => {
    if (found === -1 && at >= pos && isChip(node)) {
      found = at;
    }
    return found === -1;
  });
  return found;
}

// A stand-in for the .NET reference in the chip test hooks: it records every call as [method, ...arguments].
function recordingDotnet() {
  const calls = [];
  return { calls, invokeMethodAsync(method, ...args) { calls.push([method, ...args]); return Promise.resolve(); } };
}

// The position of the first image node at or after pos in doc, or -1.
function imageFrom(doc, pos) {
  let found = -1;
  doc.nodesBetween(pos, doc.content.size, (node, at) => {
    if (found === -1 && at >= pos && node.type === schema.nodes.image) {
      found = at;
    }
    return found === -1;
  });
  return found;
}

/**
 * Test hook (job 691): key pressed on markdown through the page's keymaps in mount's order, with the first image at
 * or after the ⟦ caret node-selected first when nodeSelected (as a click on it does), and srcs the image sources that
 * have a URL. Returns { handled, calls: [[method, ...args]], markdown, at } (at: the selected image's position)
 * as JSON. DOM-free.
 */
export function imageKeyJson(markdown, key, nodeSelected, srcs) {
  let state = markedState(markdown).state;
  const at = imageFrom(state.doc, state.selection.from);
  if (nodeSelected && at !== -1) {
    state = state.apply(state.tr.setSelection(NodeSelection.create(state.doc, at)));
  }
  const dotnet = recordingDotnet();
  const images = new Map((srcs || []).map(src => [src, "blob:" + src]));
  const name = String(key);
  const commands = pageKeymaps(dotnet, false, images).map(bindings => bindings[name]).filter(Boolean);
  const dispatch = tr => { state = state.apply(tr); };
  const handled = commands.length > 0 && chainCommands(...commands)(state, dispatch);
  return JSON.stringify({ handled, calls: dotnet.calls, markdown: serialize(state.doc), at });
}

/**
 * Test hook (job 691): removeImage's rule on markdown: { removed, markdown, undone } as JSON, where undone is the
 * markdown after an undo. DOM-free.
 */
export function removedImageJson(markdown, src, pos) {
  let state = EditorState.create({ doc: parse(markdown), plugins: [history()] });
  const tr = removeImageTr(state, src, pos);
  if (tr !== null) {
    state = state.apply(tr);
  }
  const removed = serialize(state.doc);
  undo(state, next => { state = state.apply(next); });
  return JSON.stringify({ removed: tr !== null, markdown: removed, undone: serialize(state.doc) });
}

/**
 * Test hook (job 644): key pressed on markdown with the ⟦ caret, through the page's keymaps in mount's order
 * (pageKeymaps: chip Enter, the outline keys when outline, editorKeys, baseKeymap). With nodeSelected the first chip
 * at or after the caret is node-selected first, as arrowing onto a chip does. Returns { handled, calls: [[method, raw]] (what .NET was told to
 * open), markdown } (markdown as an outline note is written when outline). With repeat (job 937) the key counts as an
 * auto-repeat of a held key, as mount's lastRepeat records it. DOM-free.
 */
export function chipKeyJson(markdown, key, nodeSelected, outline, repeat) {
  let state = markedState(markdown, !!outline).state;
  if (nodeSelected) {
    state = state.apply(state.tr.setSelection(NodeSelection.create(state.doc, chipFrom(state.doc, state.selection.from))));
  }
  const dotnet = recordingDotnet();
  const name = String(key);
  const commands = pageKeymaps(dotnet, !!outline, undefined, () => repeat === true).map(bindings => bindings[name]).filter(Boolean);
  const dispatch = tr => { state = outline ? state.applyTransaction(tr).state : state.apply(tr); };
  const handled = commands.length > 0 && chainCommands(...commands)(state, dispatch);
  const text = outline ? serializeOutline(state.doc) : serialize(state.doc);
  return JSON.stringify({ handled, calls: dotnet.calls, markdown: text });
}

/**
 * Test hook (job 644): what a click on the first chip at or after the ⟦ caret of markdown (the node right after the
 * caret when there is none) tells .NET, as the view's handleClickOn does: { opened, calls: [[method, raw, other]] } as
 * JSON. event (optional) is the click's, for its modifier keys. DOM-free.
 */
export function clickedChipJson(markdown, event) {
  const state = markedState(markdown).state;
  const at = chipFrom(state.doc, state.selection.from);
  const node = state.doc.nodeAt(at === -1 ? state.selection.from : at);
  const dotnet = recordingDotnet();
  const opened = node !== null && openChip(node, dotnet, opensOther(event));
  return JSON.stringify({ opened, calls: dotnet.calls });
}

/**
 * Test hook (job 584): as keySequenceMarkdown, in outline mode: the outline keys run first, then editorKeys, then
 * baseKeymap, and every change goes through the outline plugin (the document stays one bullet list). Returns
 * { handled, markdown, undone }, written as an outline note is (serializeOutline). DOM-free.
 */
export function outlineKeySequenceMarkdown(markdown, keys) {
  const marked = markedState(markdown, true);
  let state = marked.state;
  const dispatch = tr => { state = state.applyTransaction(tr).state; };
  const press = key => {
    noteKey(state, key, dispatch);
    const commands = [outlineKeys()[key], editorKeys()[key], baseKeymap[key]].filter(Boolean);
    return commands.length > 0 && chainCommands(...commands)(state, dispatch);
  };
  const typing = text => { state = typeText(state, marked.plugin, text, true); };
  const handled = Array.from(keys, key => {
    const name = String(key);
    if (name.startsWith("type:")) {
      typing(name.slice(5));
      return true;
    }
    return press(name);
  });
  const result = serializeOutline(state.doc);
  press("Mod-z");
  return { handled, markdown: result, undone: serializeOutline(state.doc) };
}

/**
 * Test hook (job 587): the collapse keys on markdown with the ⟦ ⟧ selection, opened with the collapsed paths, in
 * outline mode or prose. keys are as outlineKeySequenceMarkdown's ("type:<text>" types text), plus "toggle:<path>", a
 * mouse down on the toggle of the item at path. Job 693: "caret:<path>" and "caretEnd:<path>" put the caret at the
 * start / end of the textblock at path (a selection-only transaction), "extend:<path>" keeps the anchor and moves the
 * head to that textblock's start, and "reveal:<path>" jumps to its start through jumpTransaction; each is handled when
 * its path names a textblock. Every transaction is reported as the page's mount does. Returns { handled, markdown,
 * collapsed (paths after the keys), parents (paths of every item that can collapse), caret (the markdown with ⟦ at the
 * selection head), dirty (the document changed), changes (transactions that changed it), reported (the OnCollapsed
 * payloads, "OnCollapsed <json>"), hidden (the selection's from or to is in hidden sub-items) }. A toggle key is
 * handled when it made a transaction. DOM-free.
 */
export function collapseJson(markdown, collapsed, keys, outline) {
  const outlined = outline === true;
  const marked = markedState(markdown, outlined);
  let state = marked.state.reconfigure({ plugins: [...marked.state.plugins, collapsePlugin(collapsed)] });
  const start = state.doc;
  const reported = [];
  const editor = {
    collapsedJson: JSON.stringify(collapsedPaths(state)),
    view: { get state() { return state; } },
    dotnet: { invokeMethodAsync(method, json) { reported.push({ method, json }); return Promise.resolve(); } },
  };
  let changes = 0;
  const dispatch = tr => {
    const before = state;
    state = before.applyTransaction(tr).state;
    if (collapseKey.getState(state) !== collapseKey.getState(before)) {
      reportCollapsed(editor);
    }
    if (tr.docChanged) {
      changes++;
    }
  };
  const write = doc => (outlined ? serializeOutline(doc) : serialize(doc));
  const handled = Array.from(keys || [], key => {
    const name = String(key);
    if (name.startsWith("type:")) {
      const typing = { get state() { return state; }, composing: false, dispatch };
      for (const ch of Array.from(name.slice(5))) {
        const { from, to } = state.selection;
        if (!marked.plugin.props.handleTextInput(typing, from, to, ch)) {
          dispatch(state.tr.insertText(ch, from, to));
        }
      }
      return true;
    }
    if (name.startsWith("toggle:")) {
      const pos = posOfPath(state.doc, name.slice(7));
      const tr = pos >= 0 ? toggleCollapse(state, pos) : null;
      if (tr) {
        dispatch(tr);
      }
      return tr !== null;
    }
    const place = /^(caret|caretEnd|extend|reveal):(.*)$/.exec(name);
    if (place !== null) {
      const pos = posOfPath(state.doc, place[2]);
      const block = pos >= 0 ? state.doc.nodeAt(pos) : null;
      if (block === null || !block.isTextblock) {
        return false;
      }
      const start = pos + 1;
      if (place[1] === "reveal") {
        dispatch(jumpTransaction(state, start));
      } else {
        const head = place[1] === "caretEnd" ? start + block.content.size : start;
        const anchor = place[1] === "extend" ? state.selection.anchor : head;
        dispatch(state.tr.setSelection(TextSelection.create(state.doc, anchor, head)));
      }
      return true;
    }
    noteKey(state, name, dispatch);
    const commands = [...(outlined ? [outlineKeys()[name]] : []), editorKeys()[name], baseKeymap[name]].filter(Boolean);
    return commands.length > 0 && chainCommands(...commands)(state, dispatch);
  });
  const parents = [];
  collapseKey.getState(state).decorations.find().forEach(decoration => parents.push(pathOf(state.doc, decoration.from)));
  parents.sort((a, b) => (a < b ? -1 : a > b ? 1 : 0));
  const caret = state.apply(state.tr.insertText(SelectionOpen, state.selection.head)).doc;
  return JSON.stringify({
    handled,
    markdown: write(state.doc),
    collapsed: collapsedPaths(state),
    parents,
    caret: write(caret),
    dirty: !state.doc.eq(start),
    changes,
    reported: reported.map(call => call.method + " " + call.json),
    hidden: hiddenBy(state, state.selection.from) !== null || hiddenBy(state, state.selection.to) !== null,
  });
}

/**
 * Test hook (job 584): the markdown after pasting the plain text at the ⟦ caret of markdown in outline mode, or null
 * when the outline paste leaves it to the usual paste (one line, code). DOM-free.
 */
export function outlinePastedMarkdown(markdown, text) {
  const { state } = markedState(markdown, true);
  const tr = outlinePaste(state, String(text));
  return tr === null ? null : serializeOutline(state.applyTransaction(tr).state.doc);
}

/**
 * Test hook (job 584): how mount opens markdown for name with the outline flag, as JSON: { outline (the mode it
 * chose), markdown (what saving it unchanged writes), bullets (top-level bullet count), caretInBullet (the start
 * selection is in a bullet's paragraph), dirty (false: nothing changed) }. DOM-free.
 */
export function openedJson(markdown, name, outline) {
  const opened = openedDoc(String(markdown), name, outline === true);
  const state = EditorState.create({ doc: opened.doc });
  const $caret = state.selection.$from;
  const bullets = opened.doc.firstChild && opened.doc.firstChild.type === schema.nodes.bullet_list ? opened.doc.firstChild.childCount : 0;
  const editor = { head: opened.head, attrs: opened.attrs, cleanAttrs: opened.attrs, clean: opened.doc, outline: opened.outline, view: { state } };
  return JSON.stringify({
    outline: opened.outline,
    markdown: editorMarkdown(editor),
    bullets,
    caretInBullet: $caret.parent.type === schema.nodes.paragraph && $caret.depth >= 2 && $caret.node(-1).type === schema.nodes.list_item,
    dirty: editorDirty(editor),
  });
}

/**
 * Test hook (job 354): what a click at the ⟦ caret of markdown opens, as JSON: { kind: "web" | "attachment", href }
 * or null (a plain click on a web link, any other href). mod is Cmd on macOS, Ctrl elsewhere. DOM-free.
 */
export function clickedLinkJson(markdown, mod) {
  const { state } = markedState(markdown);
  return JSON.stringify(linkClick(state.doc, state.selection.from, !!mod));
}

/** Test hook (job 354): the toDOM spec of the first link mark in markdown, as JSON; null without a link. DOM-free. */
export function linkDomJson(markdown) {
  let found = null;
  parse(String(markdown)).descendants(node => {
    const link = found === null ? node.marks.find(m => m.type === schema.marks.link) : null;
    if (link) {
      found = schema.marks.link.spec.toDOM(link, true);
    }
    return found === null;
  });
  return JSON.stringify(found);
}

/** Test hook: the markdown after typing text at the ⟦ caret (or over the ⟦ ⟧ selection) of markdown. DOM-free. */
export function typedAtMarkdown(markdown, text) {
  const marked = markedState(markdown);
  return serialize(typeText(marked.state, marked.plugin, text).doc);
}

/**
 * Test hook (job 594): the doc, as docJson gives it, after typing text at the ⟦ caret (or over the ⟦ ⟧ selection) of
 * markdown through the input rules; with outline true in outline mode (outline rules and plugin). DOM-free.
 */
export function typedAtJson(markdown, text, outline) {
  const outlined = outline === true;
  const marked = markedState(markdown, outlined);
  return JSON.stringify(typeText(marked.state, marked.plugin, text, outlined).doc.toJSON());
}

/** Test hook: the markdown after ticking or unticking the index-th task item (0-based, document order) of markdown. DOM-free. */
export function toggledMarkdown(markdown, index) {
  const state = EditorState.create({ doc: parse(String(markdown)) });
  let found = -1;
  let seen = 0;
  state.doc.descendants((node, pos) => {
    if (found === -1 && node.type === schema.nodes.list_item && node.attrs.checked !== null) {
      if (seen === index) {
        found = pos;
      }
      seen++;
    }
    return found === -1;
  });
  if (found === -1) {
    throw new Error("No task item " + index + ".");
  }
  return serialize(state.apply(toggleTask(state, found)).doc);
}

/**
 * Test hook (job 602): the markdown after cycleTask (Mod-Enter) on the index-th task item (0-based, document order) of
 * markdown, applied times times (default 1). DOM-free.
 */
export function cycledMarkdown(markdown, index, times) {
  let state = EditorState.create({ doc: parse(String(markdown)) });
  let found = -1;
  let seen = 0;
  state.doc.descendants((node, pos) => {
    if (found === -1 && node.type === schema.nodes.list_item && node.attrs.checked !== null) {
      if (seen === index) {
        found = pos;
      }
      seen++;
    }
    return found === -1;
  });
  if (found === -1) {
    throw new Error("No task item " + index + ".");
  }
  const count = typeof times === "number" ? times : 1;
  for (let i = 0; i < count; i++) {
    state = state.apply(cycleTask(state, found));
  }
  return serialize(state.doc);
}

/**
 * Test hook (job 602): the li class (taskClass) of every task item of markdown, in document order, as a JSON array.
 * DOM-free.
 */
export function taskClassesJson(markdown) {
  const classes = [];
  parse(String(markdown)).descendants(node => {
    if (node.type === schema.nodes.list_item && node.attrs.checked !== null) {
      classes.push(taskClass(node));
    }
    return true;
  });
  return JSON.stringify(classes);
}

/**
 * Test hook (job 330): the markdown after toggleCarry on the index-th task item (0-based, document order) of markdown;
 * an item toggleCarry leaves alone gives markdown as it is. DOM-free.
 */
export function carriedMarkdown(markdown, index) {
  const state = EditorState.create({ doc: parse(String(markdown)) });
  let found = -1;
  let seen = 0;
  state.doc.descendants((node, pos) => {
    if (found === -1 && node.type === schema.nodes.list_item && node.attrs.checked !== null) {
      if (seen === index) {
        found = pos;
      }
      seen++;
    }
    return found === -1;
  });
  if (found === -1) {
    throw new Error("No task item " + index + ".");
  }
  const tr = toggleCarry(state, found);
  return serialize(tr ? state.apply(tr).doc : state.doc);
}

/** Test hook: changedCodeBlocks before and after typing text at the ⟦ caret of markdown, as JSON. DOM-free. */
export function changedCodeBlocksJson(markdown, text) {
  const marked = markedState(markdown);
  const after = typeText(marked.state, marked.plugin, text);
  return JSON.stringify(changedCodeBlocks(marked.state.doc, after.doc));
}

/**
 * Test hook: changedCodeBlocks before and after one transaction that replaces deleteCount top-level children of
 * markdown, starting at child index, with the top-level children of insert (empty or whitespace-only inserts
 * nothing), as JSON. DOM-free.
 */
export function changedCodeBlocksSpliceJson(markdown, index, deleteCount, insert) {
  const state = EditorState.create({ doc: parse(String(markdown)) });
  const doc = state.doc;
  let from = 0;
  for (let i = 0; i < index; i++) {
    from += doc.child(i).nodeSize;
  }
  let to = from;
  for (let i = index; i < index + deleteCount; i++) {
    to += doc.child(i).nodeSize;
  }
  const text = String(insert);
  const content = text.trim() === "" ? Fragment.empty : parse(text).content;
  const after = state.apply(state.tr.replaceWith(from, to, content));
  return JSON.stringify(changedCodeBlocks(doc, after.doc));
}

/**
 * Opens markdown in a new editor inside element; tag, link, mention and attachment clicks, drops and dirty flips call
 * back into dotnet. images ([{ src, mime, base64 }], checked by .NET) are shown inline through blob: URLs. With a
 * name, a first line "# <name>" (and the blank lines after it) is not shown: it stays on the editor as head and
 * getMarkdown writes it back unchanged. The attribute block right after it (attributeSplit) is not shown either: it
 * stays on the editor as attrs, changed only through setAttributes, and getMarkdown writes it back before the body.
 * collapsed (job 587) is the array of index paths of the bullets that open collapsed; a path that names no bullet with
 * sub-items is ignored. Every transaction that changes the collapsed paths calls OnCollapsed with them as JSON.
 */
export function mount(element, markdown, dotnet, images, name, outline, collapsed) {
  destroy(element);
  const { head, attrs, doc, outline: outlined } = openedDoc(markdown, name, outline);
  const editor = {
    view: null, head, attrs, cleanAttrs: attrs, clean: doc, dirty: false, dotnet, images: new Map(), dropPos: null, links: [], shift: false, lastKey: 0,
    lastRepeat: false,
    decisionTitles: new Map(), decisionPrefixes: null, name: typeof name === "string" ? name : "", glossary: null, workItems: null, outline: outlined,
    collapsedJson: "[]", rewrite: false, habits: null,
  };
  for (const image of images || []) {
    if (image && typeof image.src === "string" && !editor.images.has(image.src)) {
      editor.images.set(image.src, blobUrl(image.mime, image.base64));
    }
  }
  const state = EditorState.create({
    doc,
    plugins: [
      // Job 599: first, so its keys go before the list keys while it is open.
      todoMovePicker(editor),
      // Job 957: the [[ note link picker, before the list keys for the same reason.
      noteLinkPicker(editor),
      rules(outlined),
      mermaidEditing(),
      history(),
      codeHighlight(),
      escapePlugin(),
      ...(outlined ? [outlinePlugin()] : []),
      ...pageKeymaps(dotnet, outlined, editor.images, () => editor.lastRepeat).map(bindings => keymap(bindings)),
      decisionPlugin(editor),
      inlineCodeCopyPlugin(),
      decisionPicker(editor),
      glossaryPlugin(editor),
      // Job 1012: work item references and their Azure DevOps tips.
      workItemPlugin(editor),
      collapsePlugin(collapsed),
      // Job 692: tables drawn as tables while the cursor is elsewhere.
      tablePreview(),
      // Job 1182: the habit ticks of a daily note's {{habits}} line, while .NET sent habits (setHabits).
      habitsPlugin(editor),
      // Job 1116: the AI rewrite popup at a selection.
      rewritePopup(editor),
    ],
  });
  editor.collapsedJson = JSON.stringify(collapsedPaths(state));
  const view = new EditorView(element, {
    state,
    nodeViews: { list_item: listItemView, image: imageView(editor), code_block: codeView },
    attributes: { class: outlined ? "note-editor-body outline-note" : "note-editor-body", spellcheck: "true" },
    scrollMargin: { top: EditorBarMargin, right: 5, bottom: 5, left: 5 },
    dispatchTransaction(tr) {
      const before = view.state;
      view.updateState(before.apply(tr));
      if (collapseKey.getState(view.state) !== collapseKey.getState(before)) {
        reportCollapsed(editor);
      }
      if (tr.docChanged) {
        if (editor.dropPos !== null) {
          editor.dropPos = tr.mapping.map(editor.dropPos);
        }
        for (const link of editor.links) {
          link.from = tr.mapping.map(link.from, 1);
          link.to = tr.mapping.map(link.to, -1);
        }
        if (tr.getMeta(decisionEditMeta)) {
          return;
        }
        reportDirty(editor);
        // Every text change restarts .NET's auto-save pause; .NET reads nothing until the pause elapses.
        dotnet.invokeMethodAsync("OnChanged").catch(() => {});
      }
    },
    handleClickOn(view, pos, node, nodePos, event) {
      return openChip(node, dotnet, opensOther(event));
    },
    handleClick(view, pos, event) {
      const target = event && event.target;
      const ref = target && typeof target.closest === "function" ? target.closest(".decision-ref") : null;
      if (ref !== null) {
        const reference = parseReference(ref.getAttribute("data-decision"));
        if (reference !== null) {
          dotnet.invokeMethodAsync("OnDecision", reference, opensOther(event)).catch(() => {});
          return true;
        }
      }
      const link = linkClick(view.state.doc, pos, opensOther(event));
      if (link === null) {
        return false;
      }
      if (link.kind === "web") {
        dotnet.invokeMethodAsync("OnWebLink", link.href).catch(() => {});
      } else {
        dotnet.invokeMethodAsync("OnAttachment", link.href).catch(() => {});
      }
      return true;
    },
    // Smart paste (paste.js): a table or a lone link gets its own transaction; anything else, and every
    // Ctrl/Cmd+Shift+V (plain, told the way ProseMirror tells it: Shift held, the key not Insert), takes the default.
    handlePaste(view, event) {
      const data = event && event.clipboardData;
      if (!data) {
        return false;
      }
      // Pasted pictures (job 435): image files with no text go to .NET like a drop, at the selection start, whether
      // or not Shift is held; no transaction until .NET answers with insertAttachment.
      const images = pastedImages(data.files, data.getData("text/plain"));
      if (images !== null) {
        event.preventDefault();
        editor.dropPos = view.state.selection.from;
        sendDrop(dotnet, images, true);
        return true;
      }
      const tr = smartPaste(view.state, data.getData("text/plain"), editor.shift && editor.lastKey !== 45);
      if (tr === null) {
        return false;
      }
      view.dispatch(tr.setMeta("paste", true).setMeta("uiEvent", "paste"));
      const url = tr.getMeta(linkMeta);
      const text = tr.getMeta(linkTextMeta);
      if (typeof url === "string" && typeof text === "string") {
        // The caret sits between the placeholder's brackets, or after a bare URL (job 690).
        const from = view.state.selection.from - (text === url ? url.length : 1);
        editor.links.push({ url, text, from, to: from + text.length });
        if (editor.links.length > maxPendingLinks) {
          editor.links.shift();
        }
        dotnet.invokeMethodAsync("OnPasteLink", url).catch(() => {});
      }
      return true;
    },
    handleDOMEvents: {
      // Every keydown notes whether Shift is held (a paste then is a plain one, as ProseMirror tells it) and whether
      // it is an auto-repeat of a held key (chip Enter on a node-selected chip reads it, job 937). A keydown on a
      // focused chip never reaches the keymaps: a first Enter opens the chip like a click (its repeats open nothing),
      // every other key keeps its browser default (Tab moves on) and changes no text.
      keydown(view, event) {
        editor.shift = event.keyCode === 16 || event.shiftKey;
        editor.lastKey = event.keyCode;
        editor.lastRepeat = event.repeat === true;
        const node = chipNode(view, event.target);
        if (!node) {
          return false;
        }
        if (opensChip(event)) {
          event.preventDefault();
          openChip(node, dotnet, false);
        }
        return true;
      },
      // Shift let go: the next paste is not a plain one (ProseMirror's own rule).
      keyup(view, event) {
        if (event.keyCode === 16) {
          editor.shift = false;
        }
        return false;
      },
      // Dropped files: remember where they landed (the cursor when that can't be told) and hand them to .NET.
      drop(view, event) {
        const files = event.dataTransfer ? event.dataTransfer.files : null;
        if (!files || files.length === 0) {
          return false;
        }
        event.preventDefault();
        const at = view.posAtCoords({ left: event.clientX, top: event.clientY });
        editor.dropPos = at ? at.pos : view.state.selection.from;
        sendDrop(dotnet, Array.from(files));
        return true;
      },
    },
  });
  editor.view = view;
  editors.set(element, editor);
}

/**
 * Inserts the link to a stored attachment at the drop position, which then moves past it: an image node (alt name,
 * shown from base64 through a blob: URL) or the text name with a link to src.
 */
export function insertAttachment(element, src, name, isImage, mime, base64) {
  const editor = editors.get(element);
  if (!editor) {
    return;
  }
  const state = editor.view.state;
  let pos = editor.dropPos === null ? state.selection.from : Math.min(Math.max(editor.dropPos, 0), state.doc.content.size);
  const $pos = state.doc.resolve(pos);
  if (!$pos.parent.inlineContent) {
    pos = Selection.near($pos).from;
  }
  if (isImage && base64 && !editor.images.has(src)) {
    editor.images.set(src, blobUrl(mime, base64));
  }
  const node = isImage
    ? schema.nodes.image.create({ src, alt: name })
    : schema.text(name, [schema.marks.link.create({ href: src })]);
  const tr = state.tr.insert(pos, node);
  editor.dropPos = null;
  editor.view.dispatch(tr);
  editor.dropPos = pos + node.nodeSize;
}

/**
 * Job 691: removes the image node at pos in one transaction (its own undo step), only while it is still an image
 * with src. Returns whether it did; nothing changes otherwise.
 */
export function removeImage(element, src, pos) {
  const editor = editors.get(element);
  if (!editor) {
    return false;
  }
  const tr = removeImageTr(editor.view.state, src, pos);
  if (tr === null) {
    return false;
  }
  editor.view.dispatch(tr);
  return true;
}

// The transaction that adds an AI summary (job 1096) at the end of the document, or null for JSON that is none. The JSON
// holds the section as Markdown in two forms: "prose", and "outline" (one bullet, which joins an outline note's list).
// An empty last paragraph, or the one empty bullet of an empty outline note, makes room for it.
function appendSummaryTr(state, json, outline) {
  let section;
  try {
    section = JSON.parse(json);
  } catch {
    return null;
  }
  const markdown = section ? section[outline ? "outline" : "prose"] : null;
  if (typeof markdown !== "string" || markdown.length === 0) {
    return null;
  }
  const added = parse(markdown);
  const doc = state.doc;
  const end = doc.content.size;
  const tr = closeHistory(state.tr);
  if (outline) {
    if (serializeOutline(doc) === "") {
      return tr.replaceWith(0, end, added.content);
    }
    // Inside the list, after its last bullet.
    return tr.insert(end - 1, added.firstChild.content);
  }
  const last = doc.lastChild;
  const from = last && last.type === schema.nodes.paragraph && last.content.size === 0 ? end - last.nodeSize : end;
  return tr.replaceWith(from, end, added.content);
}

/**
 * Job 1096: adds the AI summary section of json (see appendSummaryTr) at the end of the note as one undo step of its own.
 * Returns whether it did; nothing changes otherwise.
 */
export function appendSummary(element, json) {
  const editor = editors.get(element);
  if (!editor) {
    return false;
  }
  const tr = appendSummaryTr(editor.view.state, json, editor.outline);
  if (tr === null) {
    return false;
  }
  editor.view.dispatch(tr);
  // What is typed next is an undo step of its own too.
  editor.view.dispatch(closeHistory(editor.view.state.tr));
  return true;
}

/**
 * Test hook, DOM-free (job 1096): an "x" typed at the start of the note called name (opened in outline mode as mount
 * does when outline), then json added times times and a "y" typed at the start. As JSON { outline, typed, markdown, undone,
 * again }: whether it opened as an outline, the whole text after the "x", after the last section, after undoing the "y"
 * and that section, and after a redo.
 */
export function appendedSummaryJson(markdown, name, outline, json, times) {
  const opened = openedDoc(String(markdown), name, !!outline);
  const plugins = [history()].concat(opened.outline ? [outlinePlugin()] : []);
  let state = EditorState.create({ doc: opened.doc, plugins });
  const text = () => noteText(opened, bodyMarkdown(opened, state.doc));
  const apply = tr => { state = state.apply(tr); };
  const type = letter => apply(state.tr.insertText(letter, Selection.atStart(state.doc).from));
  type("x");
  const typed = text();
  for (let i = 0; i < times; i++) {
    apply(appendSummaryTr(state, json, opened.outline));
    apply(closeHistory(state.tr));
  }
  const added = text();
  type("y");
  undo(state, apply);
  undo(state, apply);
  const undone = text();
  redo(state, apply);
  return JSON.stringify({ outline: opened.outline, typed, markdown: added, undone, again: text() });
}

// ---- Job 1116: the AI rewrite of a selected passage ----

// The popup's buttons: the kind .NET is told (AiRewrite.KindOf) and the label.
const RewriteKinds = [["clearer", "Clearer"], ["shorter", "Shorter"], ["formal", "More formal"]];

// The popup of each view that has the plugin, as { refresh, focus }.
const rewriteBars = new WeakMap();

// The selected range without the whitespace at its two ends, as { from, to }; from is never at the end of a textblock and
// to never at the start of one. Null unless the selection is text or everything, and holds some text that is not blank:
// a caret, a selected image or chip, and a range of only those have nothing to rewrite.
function rewriteRange(state) {
  const { selection, doc } = state;
  if (selection.empty || !(selection instanceof TextSelection || selection instanceof AllSelection)) {
    return null;
  }
  let from = -1;
  let to = -1;
  let text = false;
  doc.nodesBetween(selection.from, selection.to, (node, pos) => {
    if (node.isText) {
      const start = Math.max(selection.from - pos, 0);
      const part = node.text.slice(start, selection.to - pos);
      const lead = part.length - part.trimStart().length;
      if (lead < part.length) {
        text = true;
        from = from === -1 ? pos + start + lead : from;
        to = pos + start + part.trimEnd().length;
      }
    } else if (node.isInline && node.type !== schema.nodes.hard_break) {
      from = from === -1 ? pos : from;
      to = pos + node.nodeSize;
    }
    return true;
  });
  return text ? { from, to } : null;
}

// What is sent and replaced: { from, to, markdown, literal }, or null (rewriteRange). A range inside one textblock is
// its inline Markdown, or its literal text in a code block or link definition. A range across blocks is those blocks,
// cut at its ends, without the blocks around them.
function rewritePassage(state) {
  const range = rewriteRange(state);
  if (range === null) {
    return null;
  }
  const { from, to } = range;
  const $from = state.doc.resolve(from);
  const parent = $from.parent;
  const depth = $from.sharedDepth(to);
  if (depth === $from.depth && (parent.type.spec.code || parent.type === schema.nodes.link_definition)) {
    return { from, to, markdown: state.doc.textBetween(from, to), literal: true };
  }
  const start = $from.start(depth);
  const shared = $from.node(depth);
  const cut = shared.cut(from - start, to - start);
  const content = shared.isTextblock ? schema.nodes.paragraph.create(null, cut.content)
    : isList(shared) ? cut : cut.content;
  return { from, to, markdown: serialize(schema.topNodeType.create({ trailingNewline: false }, content)), literal: false };
}

function isList(node) {
  return node.type === schema.nodes.bullet_list || node.type === schema.nodes.ordered_list;
}

// Rewritten Markdown as blocks. The note's link definitions are read with it, so a reference link stays one. With inline
// the first line goes on in a paragraph, so nothing at its start is read as a block marker.
function rewriteBlocks(doc, markdown, inline) {
  const lead = inline ? "x " : "";
  const definitions = [];
  doc.descendants(node => {
    if (node.type === schema.nodes.link_definition) {
      definitions.push(node.textContent);
    }
    return !node.isTextblock;
  });
  let read = parse(lead + markdown);
  if (definitions.length > 0 && markdown.includes("[")) {
    const all = parse(lead + markdown + "\n\n" + definitions.join("\n") + "\n");
    const count = all.childCount - definitions.length;
    let end = 0;
    let trailing = count > 0;
    all.forEach((node, offset, index) => {
      if (index < count) {
        end = offset + node.nodeSize;
      } else {
        trailing = trailing && node.type === schema.nodes.link_definition;
      }
    });
    read = trailing ? all.cut(0, end) : read;
  }
  return inline ? read.cut(1 + lead.length).content : read.content;
}

// How many nodes can be opened at the start (side "firstChild") or end ("lastChild") of content, down to a textblock.
function openDepth(content, side) {
  let depth = 0;
  for (let node = content[side]; node && !node.isLeaf; node = node[side]) {
    depth++;
    if (node.isTextblock) {
      break;
    }
  }
  return depth;
}

// Every textblock of doc as its type and text, to tell whether two documents read the same.
function blockTexts(doc) {
  const texts = [];
  doc.descendants(node => {
    if (node.isTextblock) {
      texts.push(node.type.name + " " + node.textContent);
    }
    return !node.isTextblock;
  });
  return texts.join("\n\n");
}

// Whether the saved note would be read as the blocks doc has.
function readsBack(doc) {
  return blockTexts(parse(serialize(doc))) === blockTexts(doc);
}

// The transaction that replaces the selected passage with rewrite, or null when it may not: the passage is no longer
// sent, or something outside it would change (also once the note is saved and read again), or an outline note would no
// longer open as one. A passage in one paragraph or heading whose rewrite is one paragraph is replaced inside it;
// otherwise whole blocks are replaced as blocks, and a block cut by the selection keeps its other half.
function rewriteTr(state, sent, rewrite, outline) {
  const passage = rewritePassage(state);
  if (passage === null || typeof sent !== "string" || passage.markdown !== sent
    || typeof rewrite !== "string" || rewrite.trim() === "") {
    return null;
  }
  const doc = state.doc;
  let { from, to } = passage;
  const tr = closeHistory(state.tr);
  if (passage.literal) {
    tr.replaceWith(from, to, schema.text(rewrite));
  } else {
    const $from = doc.resolve(from);
    const $to = doc.resolve(to);
    const same = $from.sameParent($to);
    const part = from > $from.start() || (same && $from.parent.type === schema.nodes.heading);
    let content = rewriteBlocks(doc, rewrite, part && (same || $from.parent.type === schema.nodes.paragraph));
    if (same && content.childCount === 1 && content.firstChild.type === schema.nodes.paragraph) {
      tr.replaceWith(from, to, content.firstChild.content);
    } else {
      const shared = same ? $from.depth - 1 : $from.sharedDepth(to);
      // A block the passage starts or ends with is replaced whole when the passage covers it to its edge.
      let first = $from.depth;
      while (first > shared && from === $from.start(first)) {
        from = $from.before(first--);
      }
      let last = $to.depth;
      while (last > shared && to === $to.end(last)) {
        to = $to.after(last--);
      }
      // Between list items go list items, also when the rewrite left the bullets out.
      if (isList($from.node(shared))) {
        content = content.childCount === 1 && isList(content.firstChild) ? content.firstChild.content
          : Fragment.from(schema.nodes.list_item.create(null, content));
      }
      tr.replace(from, to, new Slice(content,
        Math.min(first - shared, openDepth(content, "firstChild")), Math.min(last - shared, openDepth(content, "lastChild"))));
    }
  }
  const next = tr.doc;
  const end = next.content.size - (doc.content.size - to);
  if (end < from || !next.cut(0, from).eq(doc.cut(0, from)) || !next.cut(end).eq(doc.cut(to))
    || (outline && !isOutlineBody(serializeOutline(next), ""))
    || (readsBack(doc) && !readsBack(next))) {
    return null;
  }
  return tr.setSelection(Selection.near(next.resolve(end), -1)).scrollIntoView();
}

// Mod-Alt-r: the focus to the popup's first button; nothing without a popup.
function focusRewrite(state, dispatch, view) {
  const bar = view ? rewriteBars.get(view) : undefined;
  return bar !== undefined && bar.focus();
}

// What a key does in the popup with its index-th of count buttons focused: "move" (to index), "pick", "back" or null.
function rewriteKey(key, index, count) {
  switch (key) {
    case "ArrowLeft":
      return { action: "move", index: (index + count - 1) % count };
    case "ArrowRight":
      return { action: "move", index: (index + 1) % count };
    case "Enter":
    case " ":
      return { action: "pick", index };
    case "Escape":
    case "Esc":
      return { action: "back", index };
    default:
      return null;
  }
}

// The popup's element. It is not part of the note's text: it stands beside it, with the class that scopes editor.css.
function rewriteDom(pick, back) {
  const bar = document.createElement("div");
  bar.className = "note-editor-body rewrite-popup";
  bar.setAttribute("role", "toolbar");
  bar.setAttribute("aria-label", "Rewrite with AI");
  const label = document.createElement("span");
  label.className = "rewrite-label";
  label.textContent = "Rewrite:";
  bar.appendChild(label);
  const buttons = RewriteKinds.map(([kind, text], i) => {
    const button = document.createElement("button");
    button.type = "button";
    button.className = "rewrite-pick";
    button.textContent = text;
    button.title = "Press " + rewriteKeyTitle + " in the text to get to these buttons";
    // One stop for Tab; the arrow keys move between the buttons. The key goes to the first one.
    button.tabIndex = i === 0 ? 0 : -1;
    if (i === 0) {
      button.setAttribute("aria-keyshortcuts", rewriteKeyAria);
    }
    button.addEventListener("click", () => pick(kind));
    bar.appendChild(button);
    return button;
  });
  // A click keeps the selection and the focus in the editor.
  bar.addEventListener("mousedown", event => event.preventDefault());
  bar.addEventListener("keydown", event => {
    const index = buttons.indexOf(event.target);
    if (index === -1 || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) {
      return;
    }
    const result = rewriteKey(event.key, index, buttons.length);
    if (result === null) {
      return;
    }
    event.preventDefault();
    event.stopPropagation();
    if (result.action === "move") {
      buttons[result.index].focus();
    } else if (result.action === "back") {
      back();
    } else if (!event.repeat) {
      pick(RewriteKinds[index][0]);
    }
  });
  return { bar, buttons };
}

// Puts the popup below the end of the selection or, without room there, above its start, inside the visible part of the
// note's column. Only a selection that leaves no room on either side is covered, at the column's lower edge.
function placeRewrite(view, bar, { from, to }) {
  const end = view.coordsAtPos(to);
  placePicker(bar, end);
  const region = regionOf(bar);
  if (region === null) {
    return;
  }
  // The height counts from here on: placePicker has set the width the buttons wrap in.
  const height = bar.offsetHeight;
  const box = region.getBoundingClientRect();
  const highest = box.top + EditorBarMargin;
  const lowest = box.bottom - height - 12;
  if (end.bottom <= lowest) {
    placePicker(bar, { left: end.left, bottom: Math.max(end.bottom, highest) });
    return;
  }
  const start = view.coordsAtPos(from);
  const above = start.top - height - 8;
  placePicker(bar, above >= highest ? { left: start.left, bottom: Math.min(above, lowest) }
    : { left: end.left, bottom: Math.max(lowest, highest) });
}

// The popup's plugin: shown while AI is on (setRewrite), a passage is selected (rewriteRange) and the focus is in the
// editor or the popup; while the mouse still selects it waits for the button to be let go. It dispatches nothing.
function rewritePopup(editor) {
  let popup = null;
  let selecting = false;
  const close = () => {
    if (popup !== null) {
      const { bar } = popup;
      popup = null;
      bar.remove();
    }
  };
  const inPopup = target => popup !== null && !!target && popup.bar.contains(target);
  const refresh = (view, focused) => {
    const range = editor.rewrite && !selecting && focused ? rewriteRange(view.state) : null;
    if (range === null) {
      close();
      return;
    }
    if (popup === null) {
      popup = rewriteDom(kind => editor.dotnet.invokeMethodAsync("OnRewrite", kind).catch(() => {}), () => view.focus());
      popup.bar.addEventListener("focusout", event => {
        if (!inPopup(event.relatedTarget) && !view.dom.contains(event.relatedTarget)) {
          close();
        }
      });
      (view.dom.parentNode || document.body).appendChild(popup.bar);
    }
    popup.range = range;
    placeRewrite(view, popup.bar, range);
  };
  const hasFocus = view => view.hasFocus() || inPopup(document.activeElement);
  return new Plugin({
    view(view) {
      const released = () => {
        if (selecting) {
          selecting = false;
          refresh(view, hasFocus(view));
        }
      };
      const moved = () => {
        if (popup !== null) {
          placeRewrite(view, popup.bar, popup.range);
        }
      };
      // A drag of selected text ends with dragend and no mouseup.
      document.addEventListener("mouseup", released);
      document.addEventListener("dragend", released);
      // A scroll event doesn't bubble: the column's is seen on its way down.
      document.addEventListener("scroll", moved, true);
      const page = document.defaultView;
      page.addEventListener("resize", moved);
      rewriteBars.set(view, {
        refresh: () => refresh(view, hasFocus(view)),
        focus() {
          if (popup === null) {
            return false;
          }
          popup.buttons[0].focus();
          return true;
        },
      });
      return {
        update(view, prev) {
          if (!prev || !view.state.doc.eq(prev.doc) || !view.state.selection.eq(prev.selection)) {
            refresh(view, hasFocus(view));
          }
        },
        destroy() {
          document.removeEventListener("mouseup", released);
          document.removeEventListener("dragend", released);
          document.removeEventListener("scroll", moved, true);
          page.removeEventListener("resize", moved);
          rewriteBars.delete(view);
          close();
        },
      };
    },
    props: {
      handleDOMEvents: {
        mousedown() {
          selecting = true;
          return false;
        },
        keydown() {
          selecting = false;
          return false;
        },
        focus(view) {
          refresh(view, true);
          return false;
        },
        blur(view, event) {
          if (!inPopup(event.relatedTarget)) {
            close();
          }
          return false;
        },
      },
    },
  });
}

/**
 * Job 1116: turns the rewrite popup on or off (on: a boolean; off after every mount). Changes no text, no dirty state and
 * no undo step. Returns false, changing nothing, without an editor or for a value that is not a boolean.
 */
export function setRewrite(element, on) {
  const editor = editors.get(element);
  if (!editor || typeof on !== "boolean") {
    return false;
  }
  editor.rewrite = on;
  rewriteBars.get(editor.view).refresh();
  return true;
}

/** Job 1116: the selected passage as Markdown, unsaved edits included; "" when there is none (see rewritePassage). */
export function rewriteSelection(element) {
  const editor = editors.get(element);
  const passage = editor ? rewritePassage(editor.view.state) : null;
  return passage === null ? "" : passage.markdown;
}

/**
 * Job 1116: replaces the selected passage with rewrite, read as Markdown (literal text in a code block), as one undo step
 * of its own. Only while the passage still is sent, and only when nothing outside it changes (rewriteTr). Returns whether
 * it did; nothing changes otherwise.
 */
export function replaceSelection(element, sent, rewrite) {
  const editor = editors.get(element);
  const tr = editor ? rewriteTr(editor.view.state, sent, rewrite, editor.outline) : null;
  if (tr === null) {
    return false;
  }
  editor.view.dispatch(tr);
  // What is typed next is an undo step of its own too.
  editor.view.dispatch(closeHistory(editor.view.state.tr));
  return true;
}

/**
 * Test hook, DOM-free (job 1116): the passage of markdown's ⟦ ⟧ selection (everything with all, the first chip or image
 * with node), then the passage replaced with rewrite, given that sent was sent (the passage itself when null). As JSON
 * { passage (null when no popup would show), replaced, markdown, typed (a "y" typed after it), undone (the "y" and the
 * replacement), again (a redo), outline (whether the result still opens as an outline) }.
 */
export function rewrittenJson(markdown, rewrite, sent, outline, mode) {
  let state = markedState(markdown, !!outline).state;
  if (mode === "all") {
    state = state.apply(state.tr.setSelection(new AllSelection(state.doc)));
  } else if (mode === "node") {
    const chip = chipFrom(state.doc, 0);
    state = state.apply(state.tr.setSelection(NodeSelection.create(state.doc, chip === -1 ? imageFrom(state.doc, 0) : chip)));
  }
  const text = () => bodyMarkdown({ outline: !!outline }, state.doc);
  const apply = tr => { state = state.applyTransaction(tr).state; };
  const passage = rewritePassage(state);
  const result = { passage: passage === null ? null : passage.markdown, replaced: false };
  const tr = rewriteTr(state, typeof sent === "string" ? sent : result.passage, rewrite, !!outline);
  if (tr !== null) {
    apply(tr);
    apply(closeHistory(state.tr));
    result.replaced = true;
  }
  result.markdown = text();
  result.outline = isOutlineBody(result.markdown, "");
  if (tr !== null) {
    apply(state.tr.insertText("y"));
    result.typed = text();
    undo(state, apply);
    undo(state, apply);
    result.undone = text();
    redo(state, apply);
    result.again = text();
  }
  return JSON.stringify(result);
}

/**
 * Test hook (job 1116) over a fake document: the page's own rewrite plugin on markdown's ⟦ ⟧ selection, in a stand-in
 * view, driven by steps: "on", "off", "caret", "select", "down", "up", "focus", "blur", "away" (the focus leaves the
 * popup), "at:<top>:<bottom>" (where the selection is on the page from now on), "scroll", "resize" and "key:<key>"
 * (Mod-Alt-r in the editor, any other on the focused button). Returns JSON { steps: [{ step, shown, focus (the focused
 * button's text, "editor" or ""), role, label, buttons, titles, shortcuts, top, calls, last, handled, markdown, undo }],
 * listening }, one entry per step.
 */
export function rewritePopupTest(markdown, steps) {
  let state = markedState(markdown).state;
  const selection = state.selection;
  const dotnet = recordingDotnet();
  const editor = { dotnet, rewrite: false };
  const dom = document.createElement("div");
  const host = document.createElement("div");
  host.appendChild(dom);
  const plugin = rewritePopup(editor);
  let place = { top: 0, bottom: 0 };
  const view = {
    dom,
    get state() { return state; },
    hasFocus: () => document.activeElement === dom,
    focus() { dom.focus(); plugin.props.handleDOMEvents.focus(view); },
    coordsAtPos: pos => pos <= selection.from ? { left: 0, top: place.top, bottom: place.top + 20 }
      : { left: 0, top: place.bottom - 20, bottom: place.bottom },
  };
  dom.focus();
  const drawn = plugin.spec.view(view);
  const select = next => {
    const before = state;
    state = state.apply(state.tr.setSelection(next));
    drawn.update(view, before);
  };
  const popup = () => host.children.find(child => child !== dom);
  const actions = {
    on() { editor.rewrite = true; rewriteBars.get(view).refresh(); },
    off() { editor.rewrite = false; rewriteBars.get(view).refresh(); },
    caret() { select(TextSelection.create(state.doc, selection.from)); },
    select() { select(selection); },
    down() { plugin.props.handleDOMEvents.mousedown(view); },
    up() { document.fire("mouseup", {}); },
    focus() { view.focus(); },
    blur() { document.activeElement = null; plugin.props.handleDOMEvents.blur(view, { relatedTarget: null }); },
    away() { document.activeElement = null; popup().fire("focusout", { relatedTarget: null }); },
    scroll() { document.fire("scroll", {}); },
    resize() { document.defaultView.fire("resize", {}); },
  };
  const results = steps.map(step => {
    let handled = false;
    if (step.startsWith("key:")) {
      const key = step.slice(4);
      if (key === "Mod-Alt-r") {
        handled = editorKeys()[key](state, null, view);
      } else {
        const event = { key, target: document.activeElement, stopped: false, preventDefault() { handled = true; },
          stopPropagation() { this.stopped = true; } };
        popup().fire("keydown", event);
        handled = handled && event.stopped;
      }
    } else if (step.startsWith("at:")) {
      const [top, bottom] = step.slice(3).split(":").map(Number);
      place = { top, bottom };
    } else {
      actions[step]();
    }
    const bar = popup();
    const active = document.activeElement;
    return { step, shown: bar !== undefined, focus: active === dom ? "editor" : active ? active.textContent : "",
      role: bar ? bar.attributes.role : null, label: bar ? bar.attributes["aria-label"] : null,
      buttons: bar ? bar.children.slice(1).map(button => button.tagName + ":" + button.type + ":" + button.textContent) : [],
      titles: bar ? bar.children.slice(1).map(button => button.title) : [],
      shortcuts: bar ? bar.children.slice(1).map(button => button.attributes["aria-keyshortcuts"] || "") : [],
      top: bar ? bar.style.top : null,
      calls: dotnet.calls.length, last: dotnet.calls.length > 0 ? dotnet.calls[dotnet.calls.length - 1] : null, handled,
      markdown: serialize(state.doc), undo: undoDepth(state) };
  });
  drawn.destroy();
  return JSON.stringify({ steps: results, listening: document.listening() });
}

// ---- Job 1102: a suggested todo, added as a line of its own ----

// The list item of a "- GLATER text" or "- LATER text" line, or null for any other line. A text the parser would write
// back differently ("__x__") stays plain text, so the line is saved exactly as it was given.
function todoItem(line) {
  const match = typeof line === "string" ? /^- (G?)LATER (\S[^\n]*)$/.exec(line) : null;
  if (match === null) {
    return null;
  }
  const kind = match[1] === "G" ? "global" : "local";
  const doc = parse(line);
  const item = doc.firstChild.type === schema.nodes.bullet_list ? doc.firstChild.firstChild : null;
  if (item !== null && item.attrs.checked === false && item.attrs.kind === kind && item.childCount === 1
    && item.firstChild.type === schema.nodes.paragraph && serialize(doc) === line) {
    return item;
  }
  return schema.nodes.list_item.create({ checked: false, kind, now: false },
    schema.nodes.paragraph.create(null, schema.text(match[2])));
}

// Puts item at pos, between two blocks: as the first item of a bullet list that follows there (empty paragraphs, which
// are not saved, don't count), else in a tight list of its own.
function putTodo(tr, pos, item) {
  let at = pos;
  let next = tr.doc.resolve(at).nodeAfter;
  while (next !== null && next.type === schema.nodes.paragraph && next.content.size === 0) {
    at += next.nodeSize;
    next = tr.doc.resolve(at).nodeAfter;
  }
  return next !== null && next.type === schema.nodes.bullet_list
    ? tr.insert(at + 1, item)
    : tr.insert(pos, schema.nodes.bullet_list.create({ tight: true }, item));
}

// Splits the paragraph or heading at pos after its line count (0-based), the rest as a paragraph, by its own content.
// Returns the position between the two, or -1 when the content has no line break there. A hard break keeps its "\".
function splitAfterLine(tr, pos, count) {
  const block = tr.doc.nodeAt(pos);
  let seen = 0;
  let cut = -1;
  let hard = false;
  block.forEach((node, offset) => {
    if (node.type === schema.nodes.hard_break) {
      if (cut < 0 && seen++ === count) {
        cut = offset;
        hard = true;
      }
      return;
    }
    for (let i = node.isText ? node.text.indexOf("\n") : -1; cut < 0 && i >= 0; i = node.text.indexOf("\n", i + 1)) {
      if (seen++ === count) {
        cut = offset + i;
      }
    }
  });
  if (cut < 0) {
    return -1;
  }
  let at = pos + 1 + cut;
  if (hard) {
    tr.replaceWith(at, at + 1, schema.text("\\"));
    at++;
  } else {
    tr.delete(at, at + 1);
  }
  tr.split(at, 1, [{ type: schema.nodes.paragraph }]);
  return at + 1;
}

// The same split by the block's saved lines, for formatting or a link that goes over the line break: cut in two by its
// content it would be closed and opened again, which changes the text. Each part keeps its text as it is written.
function splitSavedLines(tr, pos, lines, count) {
  const block = tr.doc.nodeAt(pos);
  const inline = text => {
    const doc = parse(text);
    const only = doc.childCount === 1 && doc.firstChild.type === schema.nodes.paragraph && serialize(doc) === text;
    return only ? doc.firstChild.content : text.length > 0 ? Fragment.from(schema.text(text)) : Fragment.empty;
  };
  const prefix = block.type === schema.nodes.heading ? "#".repeat(block.attrs.level) + " " : "";
  const first = block.copy(inline(lines.slice(0, count + 1).join("\n").slice(prefix.length)));
  const rest = schema.nodes.paragraph.create(null, inline(lines.slice(count + 1).join("\n")));
  tr.replaceWith(pos, pos + block.nodeSize, [first, rest]);
  return pos + first.nodeSize;
}

// Whether after is before with only the line todo (indented or not) and blank lines straight around it added. The lines
// both texts share at the start and at the end are counted once, so a note with many lines equal to todo stays fast.
function onlyTodoAdded(before, after, todo) {
  const old = before.split("\n");
  const lines = after.split("\n");
  const blank = line => line.trim().length === 0;
  const shorter = Math.min(old.length, lines.length);
  let start = 0;
  while (start < shorter && lines[start] === old[start]) {
    start++;
  }
  let end = 0;
  while (end < shorter && lines[lines.length - 1 - end] === old[old.length - 1 - end]) {
    end++;
  }
  return lines.some((line, n) => {
    if (line.trimStart() !== todo) {
      return false;
    }
    let above = n;
    while (above > 0 && blank(lines[above - 1])) {
      above--;
    }
    let below = n + 1;
    while (below < lines.length && blank(lines[below])) {
      below++;
    }
    const rest = old.length - (lines.length - below);
    if (above > rest || above > start || lines.length - below > end) {
      return false;
    }
    let left = above;
    while (left < rest && blank(old[left])) {
      left++;
    }
    return left === rest;
  });
}

// The transaction that adds todo (one "- GLATER ..." or "- LATER ..." line) right below line, a 1-based line of the
// whole text of opened (head, attrs and outline) with the state's document, or null when it can't. A line of the hidden
// title or of the attribute block means the start of the body. In a table, a code block, a link definition or a quote
// it goes below the whole block; in a longer paragraph the paragraph is split there. In a list item it becomes the
// item's child. Nothing but that line and blank lines around it may change in the text, so that is checked at the end.
function addTodoLineTr(state, opened, line, todo) {
  const item = todoItem(todo);
  if (item === null || !Number.isInteger(line) || line < 1) {
    return null;
  }
  const doc = state.doc;
  const body = bodyMarkdown(opened, doc);
  const before = noteText(opened, body);
  const at = line - before.slice(0, before.length - body.length).split("\n").length;
  const checked = tr => onlyTodoAdded(before, noteText(opened, bodyMarkdown(opened, tr.doc)), todo) ? tr : null;
  if (body.length === 0) {
    return checked(closeHistory(state.tr)
      .replaceWith(0, doc.content.size, schema.nodes.bullet_list.create({ tight: true }, item)));
  }
  if (at < 0) {
    return checked(putTodo(closeHistory(state.tr), 0, item));
  }

  const ends = blockEnds(doc);
  let index = 0;
  let found = -1;
  let end = -1;
  doc.descendants((node, pos) => {
    if (!node.isTextblock) {
      return true;
    }
    const last = ends[index++];
    if (found < 0 && last >= at && (node.content.size > 0 || node.type !== schema.nodes.paragraph)) {
      found = pos;
      end = last;
    }
    return false;
  });
  if (found < 0) {
    return null;
  }
  const block = doc.nodeAt(found);
  const lines = serialize(schema.topNodeType.create({ trailingNewline: false }, block)).split("\n");
  const count = at - (end - lines.length + 1);
  if (count < 0) {
    return null;
  }

  const $found = doc.resolve(found);
  for (let depth = 1; depth <= $found.depth; depth++) {
    if ($found.node(depth).type === schema.nodes.blockquote) {
      return checked(putTodo(closeHistory(state.tr), $found.after(depth), item));
    }
  }
  const whole = count === lines.length - 1
    || (block.type !== schema.nodes.paragraph && block.type !== schema.nodes.heading)
    || (block.type === schema.nodes.paragraph && tableRows(lines.join("\n")) !== null);
  if (whole) {
    return checked(putTodo(closeHistory(state.tr), found + block.nodeSize, item));
  }
  const tr = closeHistory(state.tr);
  const between = splitAfterLine(tr, found, count);
  const split = between < 0 ? null : checked(putTodo(tr, between, item));
  if (split !== null) {
    return split;
  }
  const saved = closeHistory(state.tr);
  return checked(putTodo(saved, splitSavedLines(saved, found, lines, count), item));
}

/**
 * Job 1102: adds the line todo right below line (1-based) of markdown as one undo step of its own (see addTodoLineTr).
 * markdown is the text getMarkdown gave when the line was looked up. Returns whether it did; nothing changes otherwise,
 * also when the text is another one by now.
 */
export function addTodoLine(element, markdown, line, todo) {
  const editor = editors.get(element);
  if (!editor || editorMarkdown(editor) !== markdown) {
    return false;
  }
  const tr = addTodoLineTr(editor.view.state, editor, line, todo);
  if (tr === null) {
    return false;
  }
  editor.view.dispatch(tr);
  // What is typed next is an undo step of its own too.
  editor.view.dispatch(closeHistory(editor.view.state.tr));
  return true;
}

/**
 * Test hook, DOM-free (job 1102): the note called name (opened in outline mode as mount does when outline), typed put in
 * at its end, then each [line, todo] of addsJson added and a "y" typed at the end. As JSON { outline, typed, added,
 * markdown, undone, again }: whether it opened as an outline, the whole text before the adds, whether each add was done,
 * the text after the last add, after undoing the "y" and that add, and after a redo.
 */
export function addedTodoLinesJson(markdown, name, outline, typed, addsJson) {
  const opened = openedDoc(String(markdown), name, !!outline);
  const plugins = [history()].concat(opened.outline ? [outlinePlugin()] : []);
  let state = EditorState.create({ doc: opened.doc, plugins });
  const text = () => noteText(opened, bodyMarkdown(opened, state.doc));
  const apply = tr => { state = state.apply(tr); };
  const type = letters => apply(state.tr.insertText(letters, Selection.atEnd(state.doc).from));
  if (typed.length > 0) {
    type(typed);
  }
  const before = text();
  const added = JSON.parse(addsJson).map(([line, todo]) => {
    const tr = addTodoLineTr(state, opened, line, todo);
    if (tr === null) {
      return false;
    }
    apply(tr);
    apply(closeHistory(state.tr));
    return true;
  });
  const after = text();
  type("y");
  undo(state, apply);
  undo(state, apply);
  const undone = text();
  redo(state, apply);
  return JSON.stringify({ outline: opened.outline, typed: before, added, markdown: after, undone, again: text() });
}

/**
 * Gives the link pasted as url (the oldest such paste on this mount) its page title: in one transaction, its own undo
 * step, the pasted text (the placeholder [](<url>), or a bare URL) becomes title with a link mark to url, but only while
 * the mapped range still holds exactly that text without marks. Returns whether it did; the pending link is forgotten
 * either way.
 */
export function setLinkTitle(element, url, title) {
  const editor = editors.get(element);
  if (!editor) {
    return false;
  }
  const index = editor.links.findIndex(link => link.url === url);
  if (index < 0) {
    return false;
  }
  const [link] = editor.links.splice(index, 1);
  const tr = linkTitleTransaction(editor.view.state, link.from, link.to, url, title, link.text);
  if (tr === null) {
    return false;
  }
  editor.view.dispatch(tr);
  return true;
}

/** The editor's text as Markdown: the hidden title line first, unchanged. */
export function getMarkdown(element) {
  const editor = editors.get(element);
  return editor ? editorMarkdown(editor) : "";
}

/** True when the document or the attribute block changed since it was opened or last marked clean. */
export function isDirty(element) {
  const editor = editors.get(element);
  return editor ? editorDirty(editor) : false;
}

// Job 681: the most chars selectedText hands to .NET (which keeps 200 of them); a select-all of a long note is cut
// here, after leading whitespace and whitespace runs became one space, so the cut never drops text Prefill keeps.
const MaxSelectedText = 1000;

// Job 681: the selection's text, block breaks as spaces; "" for a collapsed selection.
function selectionText(state) {
  const { from, to, empty } = state.selection;
  if (empty) {
    return "";
  }
  const text = state.doc.textBetween(from, to, " ");
  return text.length <= MaxSelectedText ? text : text.replace(/\s+/g, " ").trimStart().slice(0, MaxSelectedText);
}

/** Job 681: the text selected in the editor while it has the focus (for the search shortcut), else "". */
export function selectedText(element) {
  const editor = editors.get(element);
  if (!editor || !editor.view.hasFocus()) {
    return "";
  }
  return selectionText(editor.view.state);
}

/** Test hook (job 681): selectedText on markdown with the ⟦ ⟧ selection, without the focus check. DOM-free. */
export function selectedTextFor(markdown) {
  return selectionText(markedState(markdown).state);
}

/** Marks the current document as saved. */
export function markClean(element) {
  const editor = editors.get(element);
  if (editor) {
    editor.clean = editor.view.state.doc;
    editor.cleanAttrs = editor.attrs;
    reportDirty(editor);
  }
}

/**
 * Marks the document clean only when its Markdown still equals markdown (the text a save just wrote), and returns
 * whether it did. Compares and marks in one turn, so an edit typed while the save ran keeps the editor dirty.
 */
export function markCleanIf(element, markdown) {
  const editor = editors.get(element);
  if (!editor || editorMarkdown(editor) !== markdown) {
    return false;
  }
  editor.clean = editor.view.state.doc;
  editor.cleanAttrs = editor.attrs;
  reportDirty(editor);
  return true;
}

/** Removes the editor from element. */
export function destroy(element) {
  const editor = editors.get(element);
  if (editor) {
    editor.view.destroy();
    for (const url of editor.images.values()) {
      URL.revokeObjectURL(url);
    }
    editor.images.clear();
    editors.delete(element);
  }
}

/** Puts the cursor in the editor. */
export function focus(element) {
  const editor = editors.get(element);
  if (editor) {
    editor.view.focus();
  }
}

/** Toggles inline code in the editor of element (the toolbar button) and puts the cursor back in it. */
export function toggleInlineCodeIn(element) {
  runCommand(element, toggleInlineCode);
}

/** Toggles a code block in the editor of element (the toolbar button) and puts the cursor back in it. */
export function toggleCodeBlockIn(element) {
  runCommand(element, toggleCodeBlock);
}

function runCommand(element, command) {
  const editor = editors.get(element);
  if (editor) {
    command(editor.view.state, editor.view.dispatch, editor.view);
    editor.view.focus();
  }
}

/** The headings of the live document, as JSON [{ level, text }] (see headingList); "[]" without an editor. */
export function headings(element) {
  const editor = editors.get(element);
  return JSON.stringify(editor ? headingList(editor.view.state.doc) : []);
}

/**
 * Puts the cursor at the start of the index-th heading (0-based, document order) and scrolls it into view. Returns
 * false, changing nothing, for an index that is not a whole number in range or without an editor.
 */
export function scrollToHeading(element, index) {
  const editor = editors.get(element);
  if (!editor || !Number.isInteger(index) || index < 0) {
    return false;
  }
  const doc = editor.view.state.doc;
  let found = -1;
  let seen = 0;
  doc.descendants((node, pos) => {
    if (found >= 0) {
      return false;
    }
    if (node.type.name === "heading") {
      if (seen === index) {
        found = pos;
      }
      seen++;
      return false;
    }
    return true;
  });
  if (found < 0) {
    return false;
  }
  const view = editor.view;
  view.dispatch(jumpTransaction(view.state, found + 1));
  view.focus();
  const dom = view.nodeDOM(found);
  if (dom && typeof dom.scrollIntoView === "function") {
    dom.scrollIntoView({ block: "start" });
  }
  return true;
}

/** The rows of the editor's attribute block, as JSON [{ key, value }] (see attributeRows); "[]" without an editor. */
export function attributes(element) {
  const editor = editors.get(element);
  return editor ? attributeBlockRowsJson(editor.attrs) : "[]";
}

/**
 * Applies editsJson ([{ line, key, value }], see editAttributes) to the editor's attribute block and reports the dirty
 * state. Returns true; false, changing nothing, without an editor or for malformed edits.
 */
export function setAttributes(element, editsJson) {
  const editor = editors.get(element);
  if (!editor) {
    return false;
  }
  const attrs = editAttributes(editor.attrs, editsJson);
  if (typeof attrs !== "string") {
    return false;
  }
  editor.attrs = attrs;
  reportDirty(editor);
  return true;
}

// The transaction that turns state's document into the one parsed from body (a save's decision edits replayed; only
// the changed range is replaced, so the selection maps), out of the undo history. toBody is how the editor turns its
// document into body text (an outline note's empty bullet is no text, job 584).
function decisionEditTransaction(state, body, toBody = serialize) {
  const tr = state.tr.setMeta("addToHistory", false).setMeta(decisionEditMeta, true);
  if (body === toBody(state.doc)) {
    return tr;
  }
  const next = parse(body);
  if (state.doc.content.findDiffStart(next.content) === null) {
    return tr;
  }
  // Each changed text block gets its own small replace, so the cursor (and every other position) maps through the
  // edits and stays in its paragraph; when the blocks don't pair up, one replace over the whole changed range. The
  // changes are those between the text before and after the edits, both parsed: a "+ pro" just typed in a bullet is
  // still plain text here but a list when parsed (job 1110), and must stay as it is.
  const before = textBlocks(state.doc);
  const parsed = textBlocks(parse(toBody(state.doc)));
  const after = textBlocks(next);
  if (before.length === after.length && parsed.length === after.length
    && parsed.every((b, i) => b.node.type === after[i].node.type)) {
    for (let i = 0; i < before.length; i++) {
      const changed = diffRange(parsed[i].node.content, after[i].node.content);
      if (changed !== null) {
        if (!before[i].node.eq(parsed[i].node)) {
          break;
        }
        const at = before[i].pos + 1;
        tr.replace(tr.mapping.map(at + changed.start), tr.mapping.map(at + changed.endA),
          new Slice(after[i].node.content.cut(changed.start, changed.endB), 0, 0));
      }
    }
    if (tr.doc.eq(next) || toBody(tr.doc) === body) {
      return tr;
    }
  }
  const whole = state.tr.setMeta("addToHistory", false).setMeta(decisionEditMeta, true);
  const changed = diffRange(state.doc.content, next.content);
  return whole.replace(changed.start, changed.endA, next.slice(changed.start, changed.endB));
}

/** The text blocks of doc in document order, each with its position. */
function textBlocks(doc) {
  const blocks = [];
  doc.descendants((node, pos) => {
    if (node.isTextblock) {
      blocks.push({ node, pos });
      return false;
    }
    return true;
  });
  return blocks;
}

/** Where fragment b differs from a ({ start, endA, endB }, fragment offsets), or null when they are equal. */
function diffRange(a, b) {
  const start = a.findDiffStart(b);
  if (start === null) {
    return null;
  }
  let { a: endA, b: endB } = a.findDiffEnd(b);
  const overlap = start - Math.min(endA, endB);
  if (overlap > 0) {
    endA += overlap;
    endB += overlap;
  }
  return { start, endA, endB };
}

/**
 * The editor's parts after a save's edits (editsJson, see decisions.js applyDecisionEditsText) on its whole text
 * (head, attrs, body): { head, attrs, body }, or null for malformed edits. The tokens are only ever in the body; an
 * added decision-folder:: line goes in after the title, so the text is split again as mount splits it.
 */
function editedParts(name, head, attrs, body, editsJson) {
  const edits = readEdits(editsJson);
  if (edits === null) {
    return null;
  }
  const full = joinTitle(head, attrs + body);
  const prefix = full.length - body.length;
  const set = applySet(full, edits);
  if (edits.folder === null || hasFolderLine(set)) {
    return { head, attrs, body: set.slice(prefix) };
  }
  const split = JSON.parse(splitTitle(withFolderLine(set, edits.folder), name));
  const rest = attributeSplit(split.body);
  return { head: split.head, attrs: rest.attrs, body: rest.body };
}

/**
 * Test hook, DOM-free: the text typed ("x" unless given) at document position cursor (its own history step), then the
 * edits of editsJson replayed on markdown opened as a note called name (see mount), as JSON { markdown, paragraph, undo }:
 * the whole text afterwards, the text of the paragraph that holds the cursor, and the whole text after one undo (the
 * edits are not in the history, so the typed text is undone); null for malformed edits.
 */
export function decisionEditsMarkdown(markdown, editsJson, cursor, name, typed = "x") {
  const { head, body: afterHead } = JSON.parse(splitTitle(String(markdown), name));
  const { attrs, body } = attributeSplit(afterHead);
  let state = EditorState.create({ doc: parse(body), plugins: [history()] });
  const at = Math.max(1, Math.min(Number(cursor) || 1, state.doc.content.size - 1));
  state = state.apply(state.tr.setSelection(Selection.near(state.doc.resolve(at))));
  state = state.apply(state.tr.insertText(typed));
  state = state.apply(closeHistory(state.tr));
  const parts = editedParts(name, head, attrs, serialize(state.doc), editsJson);
  if (parts === null) {
    return JSON.stringify(null);
  }
  state = state.apply(decisionEditTransaction(state, parts.body));
  const paragraph = state.selection.$from.parent.textContent;
  const edited = joinTitle(parts.head, parts.attrs + serialize(state.doc));
  let undone = edited;
  undo(state, t => { undone = joinTitle(parts.head, parts.attrs + serialize(state.apply(t).doc)); });
  return JSON.stringify({ markdown: edited, paragraph, undo: undone });
}

/**
 * Test hook, DOM-free: the decorations of markdown given titlesJson (as setDecisionTitles takes it) and prefixesJson
 * (as setDecisionPrefixes takes it, or null), as JSON [{ text, class, title, decision }] for the references and
 * [{ pos, label, ref, offset }] for the Copy reference widgets (offset: the widget's index in the paragraph's text).
 */
export function decisionRefsJson(markdown, titlesJson, prefixesJson) {
  const doc = parse(String(markdown));
  const titles = readTitles(titlesJson) || new Map();
  const prefixes = prefixesJson === undefined || prefixesJson === null ? null : readPrefixes(prefixesJson);
  const found = referenceDecorations(doc, titles, prefixes, null);
  const refs = found.filter(d => d.from !== d.to).map(d => ({
    text: doc.textBetween(d.from, d.to),
    class: d.type.attrs.class,
    title: d.type.attrs.title,
    decision: d.type.attrs["data-decision"] || null,
  }));
  const widgets = found.filter(d => d.from === d.to).map(d => ({
    pos: d.from,
    label: d.spec.decisionCopy.label,
    ref: d.spec.decisionCopy.ref,
    offset: d.from - doc.resolve(d.from).start(),
    attrs: copyButtonAttrs(d.spec.decisionCopy.label, d.spec.decisionCopy.ref, d.spec.decisionCopy.open),
  }));
  return JSON.stringify(prefixes === null && (prefixesJson === undefined || prefixesJson === null) ? refs : { refs, widgets });
}

/**
 * Replays a save's decision edits (editsJson { set, folder }, see decisions.js applyDecisionEditsText) on the live
 * editor in one transaction, out of the undo history and without OnChanged; the cursor is mapped and stays in its
 * paragraph, and an added decision-folder:: line joins the hidden attribute block. Then marks the editor clean when its
 * text equals saved (the text the save wrote) and returns whether it did; an edit typed during the save keeps it
 * dirty. False, changing nothing, without an editor or for malformed edits.
 */
export function applyDecisionEdits(element, editsJson, saved) {
  const editor = editors.get(element);
  if (!editor) {
    return false;
  }
  const view = editor.view;
  const parts = editedParts(editor.name, editor.head, editor.attrs, bodyMarkdown(editor, view.state.doc), editsJson);
  if (parts === null) {
    return false;
  }
  editor.head = parts.head;
  editor.attrs = parts.attrs;
  const tr = decisionEditTransaction(view.state, parts.body, doc => bodyMarkdown(editor, doc));
  if (tr.docChanged) {
    view.dispatch(tr);
  }
  if (typeof saved === "string" && markCleanIf(element, saved)) {
    return true;
  }
  reportDirty(editor);
  return false;
}

/** The references of the live document ("1234", "ab12-1234"), as a JSON array (at most 500); "[]" without an editor. */
export function decisionReferencesIn(element) {
  const editor = editors.get(element);
  return editor ? decisionReferencesText(editorMarkdown(editor)) : "[]";
}

// [[ref, headline or null], ...] as a Map, or null when malformed (a ref parseReference doesn't give back as is).
function readTitles(titlesJson) {
  let rows;
  try {
    rows = JSON.parse(String(titlesJson));
  } catch {
    return null;
  }
  if (!Array.isArray(rows) || rows.length > 500) {
    return null;
  }
  const titles = new Map();
  for (const row of rows) {
    if (!Array.isArray(row) || row.length !== 2 || typeof row[0] !== "string" || parseReference(row[0]) !== row[0]) {
      return null;
    }
    const title = row[1];
    if (title !== null && (typeof title !== "string" || title.length > maxTitleLength)) {
      return null;
    }
    titles.set(row[0], title);
  }
  return titles;
}

// { own, aliases: [[prefix, alias], ...] } (lower-case prefixes; see setDecisionPrefixes) with aliases as a Map, or null.
function readPrefixes(prefixesJson) {
  let value;
  try {
    value = JSON.parse(String(prefixesJson));
  } catch {
    return null;
  }
  if (!value || typeof value !== "object" || !isPrefix(value.own) || value.own !== value.own.toLowerCase()) {
    return null;
  }
  const rows = value.aliases === undefined ? [] : value.aliases;
  if (!Array.isArray(rows) || !rows.every(row => Array.isArray(row) && row.length === 2
    && row.every(p => isPrefix(p) && p === p.toLowerCase()))) {
    return null;
  }
  return { own: value.own, aliases: new Map(rows) };
}

/**
 * Job 1182: sets the habits the editor draws at its {{habits}} line (json as HabitsView.WidgetJson builds it:
 * { habits: [{ id, name, ticked }] } or { problem }), or none for null. A meta transaction only (out of the undo
 * history): the text, the dirty state and undo stay; the drawn checkboxes take the ticks sent. Returns false, changing
 * nothing, without an editor or for malformed habits.
 */
export function setHabits(element, json) {
  const editor = editors.get(element);
  const habits = editor && json !== null && json !== undefined ? readHabits(json) : null;
  if (!editor || (habits === null && json !== null && json !== undefined)) {
    return false;
  }
  editor.habits = habits;
  editor.view.dispatch(editor.view.state.tr.setMeta(habitsKey, {}).setMeta("addToHistory", false));
  // A widget kept by its key (the ticks changed, or not at all after a refused tick) shows the stored ticks.
  for (const dom of editor.view.dom.querySelectorAll("div.habits")) {
    syncHabitBoxes(dom, habits);
  }
  return true;
}

/**
 * Job 380: sets the glossary terms from json ([[term, title], ...], at most 500) and redraws them as span.glossary-term
 * with the title. A meta transaction only (out of the undo history): the text, the dirty state and undo stay. Returns
 * false, changing nothing, without an editor or for malformed JSON.
 */
export function setGlossary(element, json) {
  const editor = editors.get(element);
  const terms = editor ? readGlossary(json) : null;
  if (terms === null) {
    return false;
  }
  editor.glossary = glossaryState(terms);
  editor.view.dispatch(editor.view.state.tr.setMeta(glossaryKey, {}).setMeta("addToHistory", false));
  return true;
}

/**
 * Test hook, DOM-free: the glossary decorations of markdown given termsJson (as setGlossary takes it), as JSON
 * [{ text, class, title }]; "[]" for malformed terms.
 */
export function glossaryDecorationsJson(markdown, termsJson) {
  const doc = parse(String(markdown));
  const found = glossaryDecorations(doc, glossaryState(readGlossary(termsJson)));
  return JSON.stringify(found.map(d => ({
    text: doc.textBetween(d.from, d.to),
    class: d.type.attrs.class,
    title: d.type.attrs.title,
  })));
}

/**
 * Test hook, DOM-free: applies setGlossary's transaction to a state of markdown with history and the glossary plugin
 * (one edit made first, so there is an undo step), as JSON { spans, sameDoc, undoBefore, undoAfter, changed }.
 */
export function glossaryMetaJson(markdown, termsJson) {
  const editor = { glossary: null };
  let state = EditorState.create({ doc: parse(String(markdown)), plugins: [history(), glossaryPlugin(editor)] });
  state = state.apply(state.tr.insertText(" x", state.doc.content.size - 1));
  const before = state;
  editor.glossary = glossaryState(readGlossary(termsJson));
  const tr = state.tr.setMeta(glossaryKey, {}).setMeta("addToHistory", false);
  state = state.apply(tr);
  return JSON.stringify({
    spans: glossaryKey.getState(state).find().length,
    sameDoc: state.doc.eq(before.doc),
    undoBefore: undoDepth(before),
    undoAfter: undoDepth(state),
    changed: tr.docChanged,
  });
}

// Job 1012: turns the hover on (keeping tips already known) or off (dropping every span and tip) on editor; whether
// the drawing changed, or null for a value that is not a boolean.
function applyWorkItemHover(editor, on) {
  if (typeof on !== "boolean") {
    return null;
  }
  if (on === (editor.workItems !== null)) {
    return false;
  }
  editor.workItems = on ? { tips: new Map() } : null;
  return true;
}

// Job 1012: keeps one tip on editor; whether the drawing changed (false for the tip it already has), or null when the
// hover is off or the tip is malformed (readTip).
function applyWorkItemTip(editor, item, text, failed) {
  const tip = readTip(item, text, failed);
  if (editor.workItems === null || tip === null) {
    return null;
  }
  const kept = editor.workItems.tips.get(item);
  if (kept !== undefined && kept.text === tip.text && kept.failed === tip.failed) {
    return false;
  }
  editor.workItems.tips.set(item, { text: tip.text, failed: tip.failed });
  return true;
}

function workItemTransaction(state) {
  return state.tr.setMeta(workItemKey, {}).setMeta("addToHistory", false);
}

/**
 * Job 1012: turns the work item hover on or off (on: a boolean). On draws every #<n> and AB#<n> as span.work-item and
 * reports a hover on one through OnWorkItemHover; off drops every span and tip. A meta transaction only (out of the
 * undo history): the text, the dirty state and undo stay. Returns false, changing nothing, without an editor or for a
 * value that is not a boolean.
 */
export function setWorkItemHover(element, on) {
  const editor = editors.get(element);
  const changed = editor ? applyWorkItemHover(editor, on) : null;
  if (changed === null) {
    return false;
  }
  if (changed) {
    editor.view.dispatch(workItemTransaction(editor.view.state));
  }
  return true;
}

/**
 * Job 1012: sets the tip of work item item (1 to 999999999): text (one line, already cleaned by .NET, at most 2000
 * chars) becomes the title of its spans, and failed (a boolean) adds class grey. A meta transaction only, as for
 * setWorkItemHover; the same tip again draws nothing. Returns false, changing nothing, without an editor, while the
 * hover is off or for a malformed tip.
 */
export function setWorkItemTip(element, item, text, failed) {
  const editor = editors.get(element);
  const changed = editor ? applyWorkItemTip(editor, item, text, failed) : null;
  if (changed === null) {
    return false;
  }
  if (changed) {
    editor.view.dispatch(workItemTransaction(editor.view.state));
  }
  return true;
}

// A state of markdown with history and the work item plugin over editor (hover on), and the tips of tipsJson applied
// (withTestTips; a malformed tip is skipped, as setWorkItemTip refuses it).
function workItemTestState(markdown, tipsJson, editor) {
  let state = EditorState.create({ doc: parse(String(markdown)), plugins: [history(), workItemPlugin(editor)] });
  applyWorkItemHover(editor, true);
  return withTestTips(state.apply(workItemTransaction(state)), tipsJson, editor);
}

// state with the tips of tipsJson ([[item, text, failed], ...]) applied on editor as setWorkItemTip applies them.
function withTestTips(state, tipsJson, editor) {
  let tips = [];
  try {
    tips = JSON.parse(String(tipsJson || "[]"));
  } catch {
    tips = [];
  }
  for (const entry of Array.isArray(tips) ? tips : []) {
    if (Array.isArray(entry) && applyWorkItemTip(editor, entry[0], entry[1], entry[2])) {
      state = state.apply(workItemTransaction(state));
    }
  }
  return state;
}

/**
 * Test hook, DOM-free: the work item decorations of markdown with the hover on and the tips of tipsJson
 * ([[item, text, failed], ...], each as setWorkItemTip takes it), as JSON [{ from, to, text, item, title, grey }]
 * (title null before a tip).
 */
export function workItemDecorationsJson(markdown, tipsJson) {
  const state = workItemTestState(markdown, tipsJson, { workItems: null, dotnet: null });
  return JSON.stringify(workItemKey.getState(state).find().map(d => ({
    from: d.from,
    to: d.to,
    text: state.doc.textBetween(d.from, d.to),
    item: Number(d.type.attrs["data-item"]),
    title: d.type.attrs.title === undefined ? null : d.type.attrs.title,
    grey: d.type.attrs.class.split(" ").includes("grey"),
  })));
}

/**
 * Test hook, DOM-free: one edit on a state of markdown with history and the work item plugin, then the tips of
 * tipsJson and the hover off, as JSON { spans (with the tips), sameDoc, undoBefore, undoAfter, spansOff } (job 1012).
 */
export function workItemMetaJson(markdown, tipsJson) {
  const editor = { workItems: null, dotnet: null };
  let state = EditorState.create({ doc: parse(String(markdown)), plugins: [history(), workItemPlugin(editor)] });
  state = state.apply(state.tr.insertText(" x", state.doc.content.size - 1));
  const before = state;
  applyWorkItemHover(editor, true);
  state = withTestTips(state.apply(workItemTransaction(state)), tipsJson, editor);
  const spans = workItemKey.getState(state).find().filter(d => d.type.attrs.title !== undefined).length;
  const sameDoc = state.doc.eq(before.doc);
  const undoAfter = undoDepth(state);
  applyWorkItemHover(editor, false);
  state = state.apply(workItemTransaction(state));
  return JSON.stringify({
    spans,
    sameDoc: sameDoc && state.doc.eq(before.doc),
    undoBefore: undoDepth(before),
    undoAfter,
    spansOff: workItemKey.getState(state).find().length,
  });
}

/**
 * Sets the titles of the referenced decisions from titlesJson ([[ref, headline or null], ...]; null for a reference
 * with no decision) and redraws the references. Returns false, changing nothing, without an editor or for malformed
 * JSON.
 */
export function setDecisionTitles(element, titlesJson) {
  const editor = editors.get(element);
  const titles = editor ? readTitles(titlesJson) : null;
  if (titles === null) {
    return false;
  }
  editor.decisionTitles = titles;
  editor.view.dispatch(editor.view.state.tr.setMeta(decisionKey, {}));
  return true;
}

/**
 * Sets the folder prefixes ({ own, aliases }: the own folder's current prefix, and for each prefix of it that this note,
 * a clashing folder's, holds as [prefix, alias] what those markers show as) and draws a Copy reference button after
 * every prefixed marker. Returns false, changing nothing, without an editor or for malformed JSON.
 */
export function setDecisionPrefixes(element, prefixesJson) {
  const editor = editors.get(element);
  const prefixes = editor ? readPrefixes(prefixesJson) : null;
  if (prefixes === null) {
    return false;
  }
  editor.decisionPrefixes = prefixes;
  editor.view.dispatch(editor.view.state.tr.setMeta(decisionKey, {}));
  return true;
}

// Job 683: the position of the first textblock of doc that starts on or after the 1-based line of the editor's whole
// text (head + attrs + body), or -1. body is doc's Markdown; its first line follows the head and attribute lines. The
// textblocks pair with markdown-it's block tokens of body in order; when their counts differ nothing is found.
function lineBlockPos(head, attrs, body, doc, line) {
  if (!Number.isInteger(line) || line < 1) {
    return -1;
  }
  const whole = joinTitle(head, joinTitle(attrs, body));
  const prefix = whole.slice(0, whole.length - body.length);
  const skipped = prefix.split("\n").length - 1;
  const starts = textblockLines(body);
  const blocks = [];
  doc.descendants((node, pos) => {
    if (node.isTextblock) {
      blocks.push(pos);
      return false;
    }
    return true;
  });
  if (blocks.length !== starts.length) {
    return -1;
  }
  const wanted = line - 1 - skipped;
  const index = starts.findIndex(start => start >= wanted);
  return index < 0 ? -1 : blocks[index];
}

/**
 * Job 683: puts the cursor at the start of the first textblock that starts on or after line (1-based, a line of
 * getMarkdown's text), scrolls it into view and focuses the editor. Returns false, changing nothing, without an editor,
 * for a line that is not a whole number of at least 1, or when no textblock starts there or later.
 */
export function scrollToLine(element, line) {
  const editor = editors.get(element);
  if (!editor) {
    return false;
  }
  const view = editor.view;
  const doc = view.state.doc;
  const found = lineBlockPos(editor.head, editor.attrs, bodyMarkdown(editor, doc), doc, line);
  if (found < 0) {
    return false;
  }
  view.dispatch(jumpTransaction(view.state, found + 1));
  view.focus();
  return true;
}

/** Job 683 test hook: the text of the textblock scrollToLine would pick in markdown opened as prose, or null. */
export function lineBlockText(markdown, line) {
  if (typeof markdown !== "string") {
    return null;
  }
  const { head, attrs, doc } = openedDoc(markdown, null, false);
  const found = lineBlockPos(head, attrs, serialize(doc), doc, line);
  return found < 0 ? null : doc.nodeAt(found).textContent;
}

/**
 * Puts the cursor at the start of the paragraph whose marker has token (as written, lower case: "ab12-1234"), scrolls
 * it into view and flashes it (decision-flash, a CSS animation). Returns false, changing nothing, for a token not in
 * the note or without an editor.
 */
export function scrollToDecision(element, token) {
  const editor = editors.get(element);
  const wanted = typeof token === "string" ? parseReference(token) : null;
  if (!editor || wanted === null || wanted !== token) {
    return false;
  }
  const view = editor.view;
  let found = -1;
  view.state.doc.descendants((node, pos) => {
    if (found >= 0 || node.type.spec.code) {
      return false;
    }
    if (node.type.name === "paragraph") {
      const marker = paragraphMarker(node);
      if (marker !== null && marker.number !== null && label(marker.prefix, marker.number) === wanted) {
        found = pos;
      }
      return false;
    }
    return !node.isTextblock;
  });
  if (found < 0) {
    return false;
  }
  view.dispatch(jumpTransaction(view.state, found + 1).setMeta(decisionKey, { flash: found }));
  view.focus();
  const dom = view.nodeDOM(found);
  if (dom && typeof dom.scrollIntoView === "function") {
    dom.scrollIntoView({ block: "center" });
  }
  return true;
}
