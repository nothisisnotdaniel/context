// Markdown <-> document. markdown-it in CommonMark mode with raw HTML off and ~~strikethrough~~ on, plus three inline
// rules that mirror the C# TagParser, NoteLinkParser and PersonParser: a [[..]], @[..] or #[..] whose text runs into a
// matched code span on its line (codeSpans, as Core's CodeSpans) is none, and tags, links and mentions are lower-cased
// with lowerInvariant, as C#'s ToLowerInvariant (job 943). The serializer writes the house style (- bullets,
// * emphasis, ** strong, ~~ strikethrough, ``` fences)
// and escapes no text (job 290): what the user typed is what the file gets. The one exception is a lone backtick that
// would pair with later code (job 1122, loneTicks): it is written \` and the parser takes that backslash out again. The
// parser keeps every other backslash escape (\*) and an entity (&amp;) as their source characters in the text, so a note
// that holds them comes back byte for byte.
import MarkdownIt from "markdown-it";
import { Fragment, Mark, Slice } from "prosemirror-model";
import { MarkdownParser, MarkdownSerializer, defaultMarkdownSerializer } from "prosemirror-markdown";
import { schema } from "./schema.js";

const MaxTagLength = 50;
const MaxTargetLength = 103;
const MaxTitleLength = 100;

const LetterRe = /^\p{L}$/u;
const LetterOrDigitRe = /^[\p{L}\p{Nd}]$/u;
const WhiteRe = /^\s$/;

function isLetter(c) { return c !== undefined && c.length === 1 && LetterRe.test(c); }
function isTagChar(c) { return c !== undefined && c.length === 1 && (LetterOrDigitRe.test(c) || c === "-" || c === "_"); }
function isWhite(c) { return c !== undefined && WhiteRe.test(c); }

// .NET's char.IsWhiteSpace, which PersonParser uses: JavaScript's \s without U+FEFF, plus U+0085.
export function isNetWhite(c) { return c !== undefined && (c === "\u0085" || (c !== "\ufeff" && WhiteRe.test(c))); }

// .NET's char.IsControl: U+0000-U+001F and U+007F-U+009F.
function isControl(c) { const code = c.charCodeAt(0); return code <= 0x1f || (code >= 0x7f && code <= 0x9f); }

// The code points .NET (CharUnicodeInfo.GetUnicodeCategory) classes as Format, as [first, last] ranges.
const FormatRanges = [
  [0xad, 0xad], [0x600, 0x605], [0x61c, 0x61c], [0x6dd, 0x6dd], [0x70f, 0x70f], [0x890, 0x891], [0x8e2, 0x8e2],
  [0x180e, 0x180e], [0x200b, 0x200f], [0x202a, 0x202e], [0x2060, 0x2064], [0x2066, 0x206f], [0xfeff, 0xfeff],
  [0xfff9, 0xfffb], [0x110bd, 0x110bd], [0x110cd, 0x110cd], [0x13430, 0x1343f], [0x1bca0, 0x1bca3],
  [0x1d173, 0x1d17a], [0xe0001, 0xe0001], [0xe0020, 0xe007f],
];

function isFormat(code) { return FormatRanges.some(([first, last]) => code >= first && code <= last); }

// SafeText.HasInvisible: true when text holds a lone surrogate, U+2028, U+2029 or a Format code point other than
// U+200D (a whole surrogate pair is one code point; its low half is never judged on its own).
function hasInvisible(text) {
  for (let i = 0; i < text.length; i++) {
    const code = text.charCodeAt(i);
    if (code >= 0xd800 && code <= 0xdbff) {
      const next = i + 1 < text.length ? text.charCodeAt(i + 1) : -1;
      if (next < 0xdc00 || next > 0xdfff) {
        return true;
      }
      if (isFormat((code - 0xd800) * 0x400 + (next - 0xdc00) + 0x10000)) {
        return true;
      }
      i++;
      continue;
    }
    if ((code >= 0xdc00 && code <= 0xdfff) || code === 0x2028 || code === 0x2029
      || (code !== 0x200d && isFormat(code))) {
      return true;
    }
  }
  return false;
}

// PersonParser.RefusedChars plus the characters NoteStore.ValidateTitle refuses on every OS.
const PersonRefused = "[<>\"|?*/\\:";

const ReservedNames = new Set([
  "CON", "PRN", "AUX", "NUL",
  "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM\u00b9", "COM\u00b2", "COM\u00b3",
  "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9", "LPT\u00b9", "LPT\u00b2", "LPT\u00b3",
]);

// PersonParser.SwapSurname: exactly one ',' with two non-empty trimmed parts gives "<second> <first>"; any other
// collapsed text is returned unchanged.
function swapSurname(collapsed) {
  const comma = collapsed.indexOf(",");
  if (comma < 0 || collapsed.indexOf(",", comma + 1) >= 0) {
    return collapsed;
  }
  const surname = collapsed.slice(0, comma).replace(/^ +| +$/g, "");
  const firstname = collapsed.slice(comma + 1).replace(/^ +| +$/g, "");
  return surname.length === 0 || firstname.length === 0 ? collapsed : firstname + " " + surname;
}

// PersonParser.Normalize: trimmed, whitespace runs become one space, "Surname, Firstname" becomes "Firstname Surname";
// null when it is empty, holds a refused, control or invisible character (hasInvisible), is over 100 chars, starts
// with a dot, ends with a dot or is a name Windows reserves.
export function normalizePerson(text) {
  let out = "";
  let pendingSpace = false;
  for (const c of text.split("")) {
    if (isNetWhite(c)) {
      pendingSpace = out.length > 0;
      continue;
    }
    if (PersonRefused.includes(c) || isControl(c)) {
      return null;
    }
    if (pendingSpace) {
      out += " ";
      pendingSpace = false;
    }
    out += c;
    // Two over the limit, as in PersonParser: the swap can drop two characters; the swapped length is checked below.
    if (out.length > MaxTitleLength + 2) {
      return null;
    }
  }
  out = swapSurname(out);
  if (out.length === 0 || out.length > MaxTitleLength || out.startsWith(".") || out.endsWith(".")
    || hasInvisible(out)) {
    return null;
  }
  const dot = out.indexOf(".");
  const stem = (dot < 0 ? out : out.slice(0, dot)).replace(/ +$/, "");
  return ReservedNames.has(stem.toUpperCase()) ? null : out;
}

// C#'s string.ToLowerInvariant: each code point lower-cased on its own (no context such as a final sigma), and kept
// as it is when the engine's mapping gives more or fewer than one code point (U+0130 gives "i" plus a dot in JS, but
// stays U+0130 in .NET). Astral letters map as in .NET (U+10400 gives U+10428).
export function lowerInvariant(text) {
  if (/^[\x00-\x7f]*$/.test(text)) {
    return text.toLowerCase();
  }
  let out = "";
  for (const c of text) {
    const lower = c.toLowerCase();
    const one = lower.length === (lower.codePointAt(0) > 0xffff ? 2 : 1);
    out += one ? lower : c;
  }
  return out;
}

/** True when an odd number of backslashes stands directly before text[at]: the character is escaped (job 1122). */
export function isEscaped(text, at) {
  let from = at;
  while (from > 0 && text[from - 1] === "\\") {
    from--;
  }
  return (at - from) % 2 === 1;
}

// Core's CodeSpans for one line: the start of every backtick run that has a later run of the same length on the line,
// in order (a run with no such match is plain text). The first backtick of an escaped run opens nothing, so such a run
// opens with the rest of it, one further on (job 1122); as a closing run it counts whole, for a backslash inside code
// is plain. The last line asked for is kept, so a line full of "[[" is scanned once.
let spanCache = { line: null, starts: [] };
export function codeSpans(line) {
  if (spanCache.line === line) {
    return spanCache.starts;
  }
  const runs = [];
  let i = line.indexOf("`");
  while (i >= 0) {
    let end = i;
    while (end < line.length && line[end] === "`") {
      end++;
    }
    runs.push({ start: i, end });
    i = end < line.length ? line.indexOf("`", end) : -1;
  }
  const starts = [];
  const later = new Set();
  for (const { start, end } of runs.reverse()) {
    const open = isEscaped(line, start) ? start + 1 : start;
    if (later.has(end - open)) {
      starts.push(open);
    }
    later.add(end - start);
  }
  starts.reverse();
  spanCache = { line, starts };
  return starts;
}

// True when a run opening a matched code span starts in src[from..to), on the line of state.src that holds from: the
// bracket text runs into code, so it is no link, mention or bracket tag (NoteLinkParser since job 163, job 943).
function runsIntoCode(src, from, to) {
  const tick = src.indexOf("`", from);
  if (tick < 0 || tick >= to) {
    return false;
  }
  const lineStart = src.lastIndexOf("\n", from - 1) + 1;
  const newline = src.indexOf("\n", from);
  const line = src.slice(lineStart, newline < 0 ? src.length : newline);
  return codeSpans(line).some(s => s + lineStart >= from && s + lineStart < to);
}

// TagParser.NormalizeBracket: trimmed, whitespace runs become one space, a letter first, then tag chars or spaces,
// at most 50 chars, lower-cased; null when it is not a tag.
export function normalizeBracket(text) {
  let out = "";
  let pendingSpace = false;
  for (const c of text.split("")) {
    if (isWhite(c)) {
      pendingSpace = out.length > 0;
      continue;
    }
    if (!(out.length === 0 ? isLetter(c) : isTagChar(c))) {
      return null;
    }
    if (pendingSpace) {
      out += " ";
      pendingSpace = false;
    }
    out += c;
    if (out.length > MaxTagLength) {
      return null;
    }
  }
  return out.length === 0 ? null : lowerInvariant(out);
}

// #tag and #[tag with spaces], as in TagParser: '#' at the start of a line or after whitespace.
function tagRule(state, silent) {
  const src = state.src;
  const pos = state.pos;
  const max = state.posMax;
  if (src[pos] !== "#" || pos + 1 >= max) {
    return false;
  }
  if (pos > 0 && !isWhite(src[pos - 1])) {
    return false;
  }
  if (src[pos + 1] === "[") {
    let close = pos + 2;
    while (close < max && src[close] !== "]" && src[close] !== "\n") {
      close++;
    }
    if (close >= max || src[close] !== "]" || src[close + 1] === "(" || runsIntoCode(src, pos + 2, close)) {
      return false;
    }
    const name = normalizeBracket(src.slice(pos + 2, close));
    if (name === null) {
      return false;
    }
    if (!silent) {
      const token = state.push("tag", "", 0);
      token.content = src.slice(pos, close + 1);
      token.meta = { tag: name };
    }
    state.pos = close + 1;
    return true;
  }
  if (!isLetter(src[pos + 1])) {
    return false;
  }
  let end = pos + 2;
  while (end < max && isTagChar(src[end])) {
    end++;
  }
  if (end - pos - 1 > MaxTagLength) {
    return false;
  }
  if (!silent) {
    const token = state.push("tag", "", 0);
    token.content = src.slice(pos, end);
    token.meta = { tag: lowerInvariant(src.slice(pos + 1, end)) };
  }
  state.pos = end;
  return true;
}

// @[Person name], as in PersonParser: '@' at the start of a line or after whitespace, then '[', text up to the first
// ']' on the line, not followed by '(' and not running into a code span.
function mentionRule(state, silent) {
  const src = state.src;
  const pos = state.pos;
  const max = state.posMax;
  if (src[pos] !== "@" || src[pos + 1] !== "[" || pos + 1 >= max) {
    return false;
  }
  if (pos > 0 && !isNetWhite(src[pos - 1])) {
    return false;
  }
  let close = pos + 2;
  while (close < max && src[close] !== "]" && src[close] !== "\n") {
    close++;
  }
  if (close >= max || src[close] !== "]" || src[close + 1] === "(" || runsIntoCode(src, pos + 2, close)) {
    return false;
  }
  const name = normalizePerson(src.slice(pos + 2, close));
  if (name === null) {
    return false;
  }
  if (!silent) {
    const token = state.push("mention", "", 0);
    token.content = src.slice(pos, close + 1);
    token.meta = { name };
  }
  state.pos = close + 1;
  return true;
}

// [[Note]], as in NoteLinkParser: text with no unescaped '[' up to the first unescaped ']' on the line, then "]]", not
// running into a code span; never after '#' or '@'. Inside it \[, \] and \\ are escapes for [, ] and \ (job 957,
// C#'s NoteLinkText); every other backslash is literal. meta.target is the trimmed text decoded (unescapeNoteLink),
// content the link as written, so it serializes back byte for byte.
function noteLinkRule(state, silent) {
  const src = state.src;
  const pos = state.pos;
  const max = state.posMax;
  if (src[pos] !== "[" || src[pos + 1] !== "[" || (pos > 0 && (src[pos - 1] === "#" || src[pos - 1] === "@"))) {
    return false;
  }
  let close = pos + 2;
  while (close < max && src[close] !== "]" && src[close] !== "[" && src[close] !== "\n") {
    if (src[close] === "\\" && close + 1 < max && isNoteLinkEscapable(src[close + 1])) {
      close += 2;
      continue;
    }
    close++;
  }
  if (close + 1 >= max || src[close] !== "]" || src[close + 1] !== "]" || runsIntoCode(src, pos + 2, close)) {
    return false;
  }
  const target = unescapeNoteLink(src.slice(pos + 2, close).trim());
  if (target.length === 0 || target.length > MaxTargetLength) {
    return false;
  }
  if (!silent) {
    const token = state.push("note_link", "", 0);
    token.content = src.slice(pos, close + 2);
    token.meta = { target };
  }
  state.pos = close + 2;
  return true;
}

// True for a character that may follow a backslash as a note link escape: '[', ']' or '\'.
function isNoteLinkEscapable(c) { return c === "[" || c === "]" || c === "\\"; }

/** C#'s NoteLinkText.Unescape: \[, \] and \\ become [, ] and \; every other backslash stays literal. */
export function unescapeNoteLink(written) {
  let out = "";
  for (let i = 0; i < written.length; i++) {
    if (written[i] === "\\" && i + 1 < written.length && isNoteLinkEscapable(written[i + 1])) {
      out += written[i + 1];
      i++;
      continue;
    }
    out += written[i];
  }
  return out;
}

/**
 * C#'s NoteLinkText.Escape: a note name as written inside [[..]]. Unchanged when it has no '[' or ']' (so such links are
 * written as before, byte for byte), else with \ as \\, [ as \[ and ] as \].
 */
export function escapeNoteLinkName(name) {
  if (!name.includes("[") && !name.includes("]")) {
    return name;
  }
  return name.replace(/[\\[\]]/g, "\\$&");
}

// An alt text of file-name characters only, written without escapes (no markup can start in it).
const PlainAlt = /^[A-Za-z0-9_.-]+$/;

// [label](.attachments/name) with a file-name label and a stored name: the label is plain text, so a name such as
// "_a_.pdf" or "a__b.pdf" stays as written (no emphasis, no escapes) and round-trips byte for byte.
const AttachmentLink = /^\[([A-Za-z0-9_.-]+)\]\((\.attachments\/[A-Za-z0-9_][A-Za-z0-9_.-]*)\)/;

function attachmentLinkRule(state, silent) {
  if (state.src[state.pos] !== "[") {
    return false;
  }
  const match = AttachmentLink.exec(state.src.slice(state.pos, state.posMax));
  if (!match) {
    return false;
  }
  if (!silent) {
    const open = state.push("link_open", "a", 1);
    open.attrs = [["href", match[2]]];
    open.meta = { raw: match[0], dest: match[2] };
    const text = state.push("text", "", 0);
    text.content = match[1];
    state.push("link_close", "a", -1);
  }
  state.pos += match[0].length;
  return true;
}

// Job 354: a web link keeps its source. The link and autolink rules run as before; on success the link_open token
// gets meta { raw, dest }: raw is the exact source ([text](dest) or <url>) and dest what stood between the parentheses
// (for an autolink, the address), and its href is the destination as written with backslash escapes and entities
// resolved, never percent-encoded or decoded. Job 977: a reference link ([a][ref], [a][] or [a]) gets meta { raw, ref }
// too: raw its exact source and ref the label it refers to as written ("ref", or "a" for [a][] and [a]); its href and
// title come from its definition (definitionRule).
function sourceRule(original, autolink) {
  return (state, silent) => {
    const start = state.pos;
    const count = state.tokens.length;
    if (!original(state, silent)) {
      return false;
    }
    if (silent) {
      return true;
    }
    let open = null;
    let openIndex = -1;
    for (let i = count; i < state.tokens.length && open === null; i++) {
      if (state.tokens[i].type === "link_open") {
        open = state.tokens[i];
        openIndex = i;
      }
    }
    if (open === null) {
      return true;
    }
    const src = state.src;
    const raw = src.slice(start, state.pos);
    if (autolink) {
      const inner = raw.slice(1, -1);
      const href = /^[A-Za-z][A-Za-z0-9+.-]{1,31}:/.test(inner) ? inner : "mailto:" + inner;
      open.attrs = [["href", href]];
      open.meta = { raw, dest: href };
      return true;
    }
    const labelEnd = state.md.helpers.parseLinkLabel(state, start, true);
    if (labelEnd < 0) {
      return true;
    }
    if (src[labelEnd + 1] !== "(") {
      return referenceSource(state, open, openIndex, start, labelEnd, raw);
    }
    // Job 690: an inline link with an empty label ([](dest), such as a pasted link's placeholder [](<url>)) would
    // become a link on no text and vanish on the next save. Its tokens give way to one text token holding the exact
    // source, which the serializer writes back unchanged (it escapes no text) and which is never read again as an
    // autolink. Text pending before the link was pushed ahead of link_open and stays.
    if (labelEnd === start + 1) {
      state.tokens.length = openIndex;
      state.tokens_meta.length = openIndex;
      const text = state.push("text", "", 0);
      text.content = raw;
      return true;
    }
    let pos = labelEnd + 2;
    while (pos < state.pos && (src[pos] === " " || src[pos] === "\n")) {
      pos++;
    }
    const dest = state.md.helpers.parseLinkDestination(src, pos, state.pos);
    const href = dest.ok ? dest.str : "";
    const title = open.attrGet("title");
    open.attrs = title ? [["href", href], ["title", title]] : [["href", href]];
    open.meta = { raw, dest: src.slice(labelEnd + 2, state.pos - 1) };
    return true;
  };
}

// Job 977: the reference link that sourceRule found at start (its text label ends at labelEnd) gets meta { raw, ref }.
// ref is the label it refers to as written: the second label of [a][ref], else the text label of [a][] and [a]. A
// reference link with empty text ([][ref]) would become a link on no text and vanish on the next save, so, as an
// inline one (job 690), its tokens give way to one text token holding the exact source.
function referenceSource(state, open, openIndex, start, labelEnd, raw) {
  if (labelEnd === start + 1) {
    state.tokens.length = openIndex;
    state.tokens_meta.length = openIndex;
    const text = state.push("text", "", 0);
    text.content = raw;
    return true;
  }
  const src = state.src;
  const full = src[labelEnd + 1] === "[" && state.pos - 1 > labelEnd + 2;
  const ref = full ? src.slice(labelEnd + 2, state.pos - 1) : src.slice(start + 1, labelEnd);
  open.meta = { raw, ref };
  return true;
}

// Job 977: markdown-it's reference block rule reads a definition ([ref]: url "title", the title may stand on the next
// line) into env.references and leaves no token, so the definition was lost on save. Wrapped, it runs as before, but
// with the destination kept as written (escapes resolved, never percent-encoded or decoded, as an inline link's href
// in sourceRule), and pushes a link_definition token holding the definition's exact source lines without their
// container prefix (a list item's indent or a quote's "> ", written again by their own nodes). meta.tight is true when
// the next line of the same container is not blank, so the definition is written without a blank line after it.
function definitionRule(original) {
  return (state, startLine, endLine, silent) => {
    if (silent) {
      return original(state, startLine, endLine, true);
    }
    const normalize = state.md.normalizeLink;
    state.md.normalizeLink = url => url;
    let found;
    try {
      found = original(state, startLine, endLine, false);
    } finally {
      state.md.normalizeLink = normalize;
    }
    if (!found) {
      return false;
    }
    const next = state.line;
    const token = state.push("link_definition", "", 0);
    token.map = [startLine, next];
    token.content = state.getLines(startLine, next, state.blkIndent, false);
    token.meta = { tight: next < endLine && !state.isEmpty(next) && state.sCount[next] >= state.blkIndent };
    return true;
  };
}

// The bundle's markdown-it: CommonMark, ~~strikethrough~~, the link source rules, the definition rule (job 977) and the tag, note-link, attachment-link
// and mention rules. keepEscapeText: the keep_escapes core rule runs (the editor's parse); without it, escapes and
// entities are read (the escape-reading parse of the old escape cleanup, job 970).
function bundleMarkdownIt(keepEscapeText) {
  const it = MarkdownIt("commonmark", { html: false, linkify: false, typographer: false });
  // Job 686: ~~text~~ is strikethrough (markdown-it's own rule, off in its commonmark preset).
  it.enable("strikethrough");
  for (const name of ["link", "autolink"]) {
    const rule = it.inline.ruler.__rules__.find(r => r.name === name);
    it.inline.ruler.at(name, sourceRule(rule.fn, name === "autolink"));
  }
  const reference = it.block.ruler.__rules__.find(r => r.name === "reference");
  it.block.ruler.at("reference", definitionRule(reference.fn), { alt: reference.alt });
  it.inline.ruler.before("link", "note_link", noteLinkRule);
  it.inline.ruler.before("link", "attachment_link", attachmentLinkRule);
  it.inline.ruler.before("link", "tag", tagRule);
  it.inline.ruler.before("link", "mention", mentionRule);
  if (keepEscapeText) {
    it.core.ruler.before("text_join", "keep_escapes", keepEscapes);
  }
  return it;
}

const md = bundleMarkdownIt(true);

// Job 602: task items in Logseq's keywords. "LATER" / "NOW" / "DONE": a local checkbox (NOW: in progress); "GLATER" /
// "GNOW" / "GDONE": a global note todo. The old boxes are still read: "[ ]" / "[x]" / "[X]" a local checkbox, "{ }" /
// "{x}" / "{X}" a global todo; "[>]" (job 330, no Logseq keyword) a local checkbox carried to the next meeting.
const TaskRe = /^(?:(G?)(LATER|NOW|DONE)|\[([ xX>])\]|\{([ xX])\})(?: |$)/;

// The task attrs a TaskRe match stands for.
function taskMeta(match) {
  if (match[2] !== undefined) {
    return { checked: match[2] === "DONE", kind: match[1] === "G" ? "global" : "local", now: match[2] === "NOW" };
  }
  if (match[3] === ">") {
    return { checked: false, kind: "carry", now: false };
  }
  const local = match[3] !== undefined;
  return { checked: (local ? match[3] : match[4]) !== " ", kind: local ? "local" : "global", now: false };
}

// Soft line breaks stay line breaks (the text keeps its wrapping), and a task keyword or box and its space at the
// start of a list item's first paragraph becomes the item's checked, kind and now attributes.
function tidy(tokens) {
  for (let i = 0; i < tokens.length; i++) {
    const token = tokens[i];
    if (token.type === "inline" && token.children) {
      for (const child of token.children) {
        if (child.type === "softbreak") {
          child.type = "text";
          child.content = "\n";
        }
      }
    }
    if (token.type === "list_item_open"
      && tokens[i + 1] && tokens[i + 1].type === "paragraph_open"
      && tokens[i + 2] && tokens[i + 2].type === "inline") {
      const children = tokens[i + 2].children || [];
      const first = children[0];
      const match = first && first.type === "text" ? TaskRe.exec(first.content) : null;
      if (match) {
        token.meta = taskMeta(match);
        first.content = first.content.slice(match[0].length);
      }
    }
  }
  return tokens;
}

// Backslash escapes and entities stay as written: each text_special token (markdown-it 14) becomes its source text
// before text_join merges it into the text around it.
function keepEscapes(state) {
  const visit = tokens => {
    for (const token of tokens) {
      if (token.type === "text_special") {
        token.content = token.markup;
      }
      if (token.children) {
        visit(token.children);
      }
    }
  };
  visit(state.tokens);
}

const tokenizer = { parse: (text, env) => listTightness(tidy(md.parse(text, env)), text) };

// The index of the token that closes the block opened at tokens[i] (same level, nesting -1), or tokens.length.
function closeIndex(tokens, i) {
  const level = tokens[i].level;
  for (let j = i + 1; j < tokens.length; j++) {
    if (tokens[j].level === level && tokens[j].nesting === -1) {
      return j;
    }
  }
  return tokens.length;
}

// Job 584: every list gets its tight flag as meta.tight on its open token. markdown-it hides the paragraphs of a tight
// list, so the first paragraph straight inside one of its items tells. A list whose items hold no paragraph of their
// own (only "- ## Heading" items, fenced blocks, nested lists or empty items) gets it from the source, as markdown-it
// decides it: loose when a blank line ends an item that is not the last, or stands between two blocks of an item.
function listTightness(tokens, text) {
  const lines = text.split("\n");
  const blank = n => n >= 0 && n < lines.length && /^[ \t]*$/.test(lines[n]);
  for (let i = 0; i < tokens.length; i++) {
    const open = tokens[i];
    if (open.type !== "bullet_list_open" && open.type !== "ordered_list_open") {
      continue;
    }
    const end = closeIndex(tokens, i);
    let paragraph = null;
    const items = [];
    for (let j = i + 1; j < end; j++) {
      if (paragraph === null && tokens[j].level === open.level + 2 && tokens[j].type === "paragraph_open") {
        paragraph = tokens[j].hidden;
      }
      if (tokens[j].level === open.level + 1 && tokens[j].type === "list_item_open") {
        items.push(j);
      }
    }
    if (paragraph !== null) {
      open.meta = Object.assign({}, open.meta, { tight: paragraph });
      continue;
    }
    let tight = true;
    items.forEach((at, k) => {
      const map = tokens[at].map;
      if (k < items.length - 1 && map && map[1] - map[0] > 1 && blank(map[1] - 1)) {
        tight = false;
      }
      const children = [];
      const close = closeIndex(tokens, at);
      for (let j = at + 1; j < close; j++) {
        if (tokens[j].level === tokens[at].level + 1 && tokens[j].nesting !== -1 && tokens[j].map) {
          children.push(tokens[j].map);
        }
      }
      for (let c = 1; c < children.length; c++) {
        for (let n = children[c - 1][1] - 1; n < children[c][0]; n++) {
          tight = tight && !blank(n);
        }
      }
    });
    open.meta = Object.assign({}, open.meta, { tight });
  }
  return tokens;
}

// Job 1110: the side of the bullet list opened at tokens[i]: a list that starts a bullet of another list is a pro when it
// is written with "+" ("- + x"), else a con ("- - x"); null for every other list.
function listSide(tokens, i) {
  const item = tokens[i - 1];
  if (!item || item.type !== "list_item_open" || !["-", "*", "+"].includes(item.markup)) {
    return null;
  }
  return tokens[i].markup === "+" ? "pro" : "con";
}

function listIsTight(tokens, i) {
  if (tokens[i].meta && typeof tokens[i].meta.tight === "boolean") {
    return tokens[i].meta.tight;
  }
  while (++i < tokens.length) {
    if (tokens[i].type !== "list_item_open") {
      return tokens[i].hidden;
    }
  }
  return false;
}

// ---- Job 354: link sources ----

// The pieces of a link's text, as one string: each text run with its marks (the ones inside the link), each atom by
// its raw text. The parser and the serializer build it the same way, so a link whose text, marks inside it and atoms
// are unchanged gets the same signature and is written back as its source.
function signature(pieces) {
  const merged = [];
  for (const piece of pieces) {
    const last = merged[merged.length - 1];
    if (piece.atom === null && last && last.atom === null && last.marks === piece.marks) {
      last.text += piece.text;
    } else if (piece.atom !== null || piece.text.length > 0) {
      merged.push({ marks: piece.marks, text: piece.text, atom: piece.atom });
    }
  }
  return merged.map(p => p.atom !== null ? "\ufffc" + p.atom : "<" + p.marks + ">" + p.text).join("\u0001");
}

const markTokens = {
  em_open: ["em", 1], em_close: ["em", -1], strong_open: ["strong", 1], strong_close: ["strong", -1],
  s_open: ["strikethrough", 1], s_close: ["strikethrough", -1],
};
const atomTokens = new Set(["tag", "note_link", "mention"]);

// The link mark's attrs from its link_open token at tokens[i]: href and title, and (job 354) the source raw and dest
// with the signature of the text up to link_close and the marks every text piece in it carries (inner); a reference
// link (job 977) has ref, the label it refers to as written, in place of dest.
function linkAttrs(tok, tokens, i) {
  const attrs = { href: tok.attrGet("href"), title: tok.attrGet("title") || null, raw: null, dest: null, ref: null, sig: null, inner: null };
  if (!tok.meta || typeof tok.meta.raw !== "string") {
    return attrs;
  }
  const open = new Map();
  const pieces = [];
  for (let j = i + 1; j < tokens.length && tokens[j].type !== "link_close"; j++) {
    const t = tokens[j];
    const markDelta = markTokens[t.type];
    if (markDelta) {
      open.set(markDelta[0], (open.get(markDelta[0]) || 0) + markDelta[1]);
      continue;
    }
    const marks = [...open.keys()].filter(name => open.get(name) > 0);
    if (t.type === "text") {
      pieces.push({ marks: marks.sort().join(","), text: t.content, atom: null });
    } else if (t.type === "code_inline") {
      pieces.push({ marks: marks.concat("code").sort().join(","), text: t.content.replace(/\n$/, ""), atom: null });
    } else if (atomTokens.has(t.type)) {
      pieces.push({ marks: "", text: "", atom: t.content });
    } else {
      pieces.push({ marks: "", text: "", atom: t.type === "hardbreak" ? "hard_break" : t.type });
    }
  }
  return Object.assign(attrs, {
    raw: tok.meta.raw,
    dest: typeof tok.meta.dest === "string" ? tok.meta.dest : null,
    ref: typeof tok.meta.ref === "string" ? tok.meta.ref : null,
    sig: signature(pieces),
    inner: innerMarks(pieces),
  });
}

// The marks every text piece carries, sorted and joined by ","; "" without text.
function innerMarks(pieces) {
  const texts = pieces.filter(p => p.atom === null && p.text.length > 0).map(p => p.marks.split(",").filter(Boolean));
  if (texts.length === 0) {
    return "";
  }
  return texts[0].filter(name => texts.every(marks => marks.includes(name))).join(",");
}

const chipTypes = new Set(["tag", "noteLink", "mention"]);

// The signature of the link run (inline nodes that all carry link) and the marks around the link: { sig, outer }.
function runSignature(run, link) {
  const texts = run.filter(node => node.isText);
  const own = node => node.marks.filter(m => m.type !== link.type);
  let common = own(texts.length > 0 ? texts[0] : run[0]);
  for (const node of texts) {
    common = common.filter(m => m.isInSet(node.marks));
  }
  const inner = new Set((link.attrs.inner || "").split(",").filter(Boolean));
  const outer = common.filter(m => !inner.has(m.type.name));
  const pieces = run.map(node => {
    if (node.isText) {
      const names = own(node).filter(m => !m.isInSet(outer)).map(m => m.type.name);
      return { marks: names.sort().join(","), text: node.text, atom: null };
    }
    if (chipTypes.has(node.type.name)) {
      return { marks: "", text: "", atom: node.attrs.raw };
    }
    return { marks: "", text: "", atom: node.type.name };
  });
  return { sig: signature(pieces), outer };
}

// The source of the link run as one text node with the marks around the link, when the run still has the text, inner
// marks and atoms it was parsed with; else null.
function sourceText(run, link) {
  const { sig, outer } = runSignature(run, link);
  return sig === link.attrs.sig ? schema.text(link.attrs.raw, outer) : null;
}

// The inline content with every link run that is unchanged since it was parsed or typed written as its source text.
function withLinkSources(content) {
  const nodes = [];
  content.forEach(node => nodes.push(node));
  const out = [];
  let changed = false;
  for (let i = 0; i < nodes.length;) {
    const link = nodes[i].marks.find(m => m.type === schema.marks.link);
    if (!link || typeof link.attrs.raw !== "string") {
      out.push(nodes[i]);
      i++;
      continue;
    }
    let end = i;
    while (end < nodes.length && link.isInSet(nodes[end].marks)) {
      end++;
    }
    const run = nodes.slice(i, end);
    const text = sourceText(run, link);
    if (text !== null) {
      out.push(text);
      changed = true;
    } else {
      out.push(...run);
    }
    i = end;
  }
  return changed ? Fragment.from(out) : content;
}

// The document with change applied to the inline content of every textblock (change returns the content it was given
// when nothing changes).
function mapTextblocks(node, change) {
  if (node.isTextblock) {
    const content = change(node.content, node);
    return content === node.content ? node : node.copy(content);
  }
  if (node.isLeaf || node.childCount === 0) {
    return node;
  }
  const children = [];
  let changed = false;
  node.forEach(child => {
    const next = mapTextblocks(child, change);
    changed = changed || next !== child;
    children.push(next);
  });
  return changed ? node.copy(Fragment.from(children)) : node;
}

// The labels a document's link definitions define, normalized as markdown-it does.
function definedLabels(doc) {
  const labels = new Set();
  doc.descendants(node => {
    const label = node.type === schema.nodes.link_definition ? /^\s*\[((?:\\.|[^\\\]])*)\]:/.exec(node.textContent) : null;
    if (label !== null) {
      labels.add(md.utils.normalizeReference(label[1]));
    }
    return !node.isTextblock;
  });
  return labels;
}

// The document as the serializer writes it: the backslashes of job 1122 added, then every unchanged link as its source.
// A link's source is kept only when the backslashes in its text are the ones its backticks need now.
function writtenDoc(doc) {
  return mapTextblocks(changeLoneTicks(doc, false), withLinkSources);
}

// ---- Job 1122: a lone backtick before code ----

const Ticks = /`+/g;

// The fence length of each code text of texts (in order) in a link's source, up to the first one not found. A closing
// fence is a whole backtick run, so each run of raw is looked at once as one: the text stands right before it, or one
// space before it with one space on the other side too, and after a run at least as long. The text is compared only
// when it holds no run of the fence's length (it would end there) and so the previous run of that length (ending at
// before) ends ahead of it, so the compared stretches never overlap and the work stays linear on long backtick runs.
function sourceFences(raw, texts) {
  const runs = [...raw.matchAll(Ticks)].map(m => ({ start: m.index, length: m[0].length }));
  const lengthByEnd = new Map(runs.map(run => [run.start + run.length, run.length]));
  const endByLength = new Map();
  for (const run of runs) {
    run.before = endByLength.get(run.length) || 0;
    endByLength.set(run.length, run.start + run.length);
  }
  const lengths = [];
  let from = 0;
  let next = 0;
  for (const text of texts) {
    const inner = new Set([...text.matchAll(Ticks)].map(m => m[0].length));
    const closes = ({ start, length, before }, pad) => {
      const at = start - pad - text.length;
      return at - pad - length >= from && before <= at && lengthByEnd.get(at - pad) >= length
        && (pad === 0 || (raw[at - 1] === " " && raw[start - 1] === " ")) && raw.startsWith(text, at);
    };
    while (next < runs.length && (inner.has(runs[next].length) || !(closes(runs[next], 1) || closes(runs[next], 0)))) {
      next++;
    }
    if (next === runs.length) {
      break;
    }
    lengths.push(runs[next].length);
    from = runs[next].start + runs[next].length;
    next++;
  }
  return lengths;
}

// How the links of a textblock's nodes are written: atoms holds the nodes that are an unchanged autolink's text, which
// the parser never reads as code; fences the backtick run length of each code node in an unchanged link; tails the text
// after the last node of a [text](dest) or [text][ref] link. Unchanged is judged without the backslashes of backticks.
function linkWriting(nodes) {
  const atoms = new Set();
  const fences = new Map();
  const tails = new Map();
  // Each run of backslashes is matched once, whole, so a long one with no backtick after it stays linear.
  const plain = text => text.replace(/\\+(`?)/g, (run, tick) => tick || run);
  for (let i = 0; i < nodes.length;) {
    const link = nodes[i].marks.find(m => m.type === schema.marks.link);
    if (!link) {
      i++;
      continue;
    }
    let end = i;
    while (end < nodes.length && link.isInSet(nodes[end].marks)) {
      end++;
    }
    const { raw, sig, ref, dest, href, title } = link.attrs;
    const run = nodes.slice(i, end);
    const same = typeof raw === "string" && typeof sig === "string" && plain(runSignature(run, link).sig) === plain(sig);
    if (same && raw[0] === "<") {
      run.forEach((_, k) => atoms.add(i + k));
    } else {
      tails.set(end - 1, typeof ref === "string" ? ref : typeof dest === "string" ? dest : destination(href, title));
      const code = same ? run.map((_, k) => i + k).filter(k => isCode(nodes[k])) : [];
      sourceFences(raw, code.map(k => nodes[k].text)).forEach((length, n) => fences.set(code[n], length));
    }
    i = end;
  }
  return { atoms, fences, tails };
}

// The links with no text in text, [](dest) and [][ref], as [{ from, to }]: the document keeps them as text (job 690), but
// the parser reads their backticks as part of a link, so they open no code. defined tells whether a label has a definition.
function emptyLinks(text, defined) {
  const found = [];
  const skipSpace = pos => {
    while (text[pos] === " " || text[pos] === "\n") {
      pos++;
    }
    return pos;
  };
  const { parseLinkDestination, parseLinkTitle } = md.helpers;
  for (let i = text.indexOf("[]"); i >= 0; i = text.indexOf("[]", i + 2)) {
    let to = -1;
    if (isEscaped(text, i)) {
      continue;
    }
    if (text[i + 2] === "(") {
      const dest = parseLinkDestination(text, skipSpace(i + 3), text.length);
      const after = dest.ok && md.validateLink(dest.str) ? skipSpace(dest.pos) : -1;
      const title = after > dest.pos ? parseLinkTitle(text, after, text.length) : { ok: false };
      const end = title.ok ? skipSpace(title.pos) : after;
      to = end >= 0 && text[end] === ")" ? end + 1 : -1;
    } else if (text[i + 2] === "[") {
      const end = text.indexOf("]", i + 3);
      to = end > i + 3 && end - i < 1000 && defined(text.slice(i + 3, end)) ? end + 1 : -1;
    }
    if (to >= 0) {
      found.push({ from: i, to });
      i = to - 2;
    }
  }
  return found;
}

function isCode(node) {
  return node.isText && node.marks.some(m => m.type === schema.marks.code);
}

// Whether nothing is written between two neighbouring nodes but their own text: both carry the same marks beside code.
function writtenTogether(a, b) {
  const marks = node => node.marks.filter(m => m.type !== schema.marks.code);
  return Mark.sameSet(marks(a), marks(b));
}

/**
 * The backtick runs of a textblock's nodes in the order they are written: { length, code, ... }. A text run also has
 * node and at (its place), escaped, lone, and before / after (it touches the fence of the code before / after it). A text run
 * that touches the fence after it is one run with that fence in the file, so the fence has the length of both.
 */
function writtenRuns(nodes, defined) {
  const { atoms, fences, tails } = linkWriting(nodes);
  const runs = [];
  const add = (text, code) => {
    for (const m of text.matchAll(Ticks)) {
      runs.push({ length: m[0].length, code });
    }
  };
  nodes.forEach((node, i) => {
    if (isCode(node)) {
      let longest = 0;
      for (const m of node.text.matchAll(Ticks)) {
        longest = Math.max(longest, m[0].length);
      }
      const fence = fences.get(i) || longest + 1;
      const touching = runs.length > 0 && runs[runs.length - 1].after === true ? runs[runs.length - 1].length : 0;
      runs.push({ length: touching + fence, code: true });
      add(node.text, true);
      runs.push({ length: fence, code: true });
    } else if (node.isText && !atoms.has(i)) {
      const next = nodes[i + 1];
      const afterCode = i > 0 && isCode(nodes[i - 1]) && writtenTogether(nodes[i - 1], node);
      const beforeCode = next !== undefined && isCode(next) && writtenTogether(node, next);
      const empty = emptyLinks(node.text, defined);
      let at = 0;
      for (const m of node.text.matchAll(Ticks)) {
        while (at < empty.length && empty[at].to <= m.index) {
          at++;
        }
        if (at < empty.length && empty[at].from <= m.index) {
          runs.push({ length: m[0].length, code: false });
          continue;
        }
        const escaped = isEscaped(node.text, m.index);
        runs.push({
          length: m[0].length, code: false, node: i, at: m.index, escaped,
          // Without its backslash an escaped backtick right after another one ("\`\`") would be one run with it.
          lone: m[0].length === 1 && !(escaped && node.text[m.index - 2] === "`"),
          before: afterCode && m.index === (escaped ? 1 : 0), after: beforeCode && m.index + m[0].length === node.text.length,
        });
      }
    } else if (node.isText) {
      add(node.text, false);
    } else if (node.type === schema.nodes.image) {
      add((node.attrs.alt || "") + " " + node.attrs.src + " " + (node.attrs.title || ""), false);
    } else if (typeof node.attrs.raw === "string") {
      add(node.attrs.raw, false);
    }
    if (tails.has(i)) {
      add(tails.get(i), false);
    }
  });
  return runs;
}

/**
 * The lone backticks of an inline content that need a backslash, as [{ node, at, escaped }] in order: a run of one in
 * plain text that touches a code span's fence with code after it, or whose next run of one, past the pairs already
 * made, belongs to a code span. escaped tells that its backslash is in the text already. Read from the last run back
 * and then once forward, so the work is linear in the backticks.
 */
function loneTicks(content, defined) {
  const nodes = [];
  content.forEach(node => nodes.push(node));
  if (!nodes.some(isCode)) {
    return [];
  }
  const runs = writtenRuns(nodes, defined);
  const nextOfLength = new Map();
  let codeFollows = false;
  for (let i = runs.length - 1; i >= 0; i--) {
    const run = runs[i];
    if (!run.code && run.node !== undefined) {
      const opens = run.escaped && run.length > 1 ? run.length - 1 : run.length;
      run.next = nextOfLength.has(opens) ? nextOfLength.get(opens) : -1;
      run.codeFollows = codeFollows;
    }
    codeFollows = codeFollows || run.code;
    if (run.after !== true) {
      nextOfLength.set(run.length, i);
    }
  }
  const found = [];
  for (let i = 0; i < runs.length; i++) {
    const run = runs[i];
    if (run.node === undefined) {
      continue;
    }
    const pairs = run.next >= 0;
    if (run.lone && run.codeFollows && (run.before || run.after || (pairs && runs[run.next].code))) {
      found.push({ node: run.node, at: run.at, escaped: run.escaped });
    } else if (pairs && !(run.length === 1 && run.escaped)) {
      i = run.next;
    }
  }
  return found;
}

// The content with each text node of nodes that ticks name rewritten by change(text, positions), positions ascending.
function changeTicks(content, ticks, change) {
  if (ticks.length === 0) {
    return content;
  }
  const places = new Map();
  for (const { node, at } of ticks) {
    if (!places.has(node)) {
      places.set(node, []);
    }
    places.get(node).push(at);
  }
  const nodes = [];
  content.forEach((node, _, i) => {
    nodes.push(places.has(i) ? schema.text(change(node.text, places.get(i)), node.marks) : node);
  });
  return Fragment.from(nodes);
}

// text with the pieces between cuts joined by glue; skip characters after each cut are dropped.
function cutAt(text, cuts, skip, glue) {
  const parts = [];
  let from = 0;
  for (const cut of cuts) {
    parts.push(text.slice(from, cut));
    from = cut + skip;
  }
  parts.push(text.slice(from));
  return parts.join(glue);
}

// Saving (hide false): doc with a backslash before each lone backtick that needs one and has none. Opening (hide true):
// doc without the backslashes that saving would add again; any other \` stays as it is.
function changeLoneTicks(doc, hide) {
  let labels = null;
  const defined = label => {
    labels = labels || definedLabels(doc);
    return labels.has(md.utils.normalizeReference(label));
  };
  return mapTextblocks(doc, (content, block) => {
    if (block.type.spec.code || block.type === schema.nodes.link_definition) {
      return content;
    }
    const ticks = loneTicks(content, defined).filter(t => t.escaped === hide);
    return changeTicks(content, ticks, (text, at) => hide ? cutAt(text, at.map(i => i - 1), 1, "") : cutAt(text, at, 0, "\\"));
  });
}

// A destination for a link that has no source (a pasted page title, a link the user made): the href as is when it has no
// whitespace, no angle bracket and balanced parentheses, else in <>; and its title. No backslash is added to the href.
function destination(href, title) {
  const text = typeof href === "string" ? href : "";
  let depth = 0;
  let balanced = true;
  for (const c of text) {
    depth += c === "(" ? 1 : c === ")" ? -1 : 0;
    balanced = balanced && depth >= 0;
  }
  const plain = balanced && depth === 0 && !/[\s<>]/.test(text) && text.length > 0;
  const dest = plain ? text : "<" + text + ">";
  return title ? dest + " \"" + title.replace(/"/g, "\\\"") + "\"" : dest;
}

/** The link mark (job 354) for a link whose source is raw: attrs as the parser gives them, so it is saved as raw. */
export function sourceLink(raw) {
  const para = parser.parse(String(raw)).firstChild;
  if (!para || para.type !== schema.nodes.paragraph || para.childCount === 0) {
    return null;
  }
  const link = para.firstChild.marks.find(m => m.type === schema.marks.link);
  if (!link || link.attrs.raw !== raw) {
    return null;
  }
  let whole = true;
  para.forEach(node => {
    whole = whole && link.isInSet(node.marks);
  });
  return whole ? { link, content: para.content } : null;
}

/**
 * Job 354: true when href is a web link a Cmd/Ctrl+click may open: http:, https: or mailto: (any case), at most 2048
 * chars, no whitespace, control or invisible character (hasInvisible). .NET checks it again (WebLink.TryParse).
 */
export function webHref(href) {
  return typeof href === "string" && href.length > 0 && href.length <= 2048
    && /^(?:https?|mailto):/i.test(href) && !/[\s\u0000-\u001f\u007f-\u009f]/.test(href) && !hasInvisible(href);
}

/**
 * Job 1004: true when href is an inbox line's Open in Outlook link a Cmd/Ctrl+click may open: "outlook:" (any case)
 * plus an EntryID of 2 to 512 hex digits, even length (.NET checks it again, FlaggedMailLine.TryParseLink).
 */
export function mailHref(href) {
  if (typeof href !== "string" || !/^outlook:/i.test(href)) {
    return false;
  }
  const id = href.slice("outlook:".length);
  return id.length >= 2 && id.length <= 512 && id.length % 2 === 0 && /^[0-9A-Fa-f]+$/.test(id);
}

const tokenSpec = {
  blockquote: { block: "blockquote" },
  paragraph: { block: "paragraph" },
  list_item: { block: "list_item", getAttrs: tok => tok.meta && typeof tok.meta.checked === "boolean"
    ? { checked: tok.meta.checked, kind: tok.meta.kind, now: tok.meta.now === true }
    : { checked: null, kind: null, now: false } },
  bullet_list: { block: "bullet_list", getAttrs: (_, tokens, i) => ({ tight: listIsTight(tokens, i), side: listSide(tokens, i) }) },
  ordered_list: { block: "ordered_list", getAttrs: (tok, tokens, i) => ({ order: +tok.attrGet("start") || 1, tight: listIsTight(tokens, i) }) },
  heading: { block: "heading", getAttrs: tok => ({ level: +tok.tag.slice(1) }) },
  code_block: { block: "code_block", noCloseToken: true },
  fence: { block: "code_block", getAttrs: tok => ({ params: tok.info || "", fence: tok.markup || "" }), noCloseToken: true },
  hr: { node: "horizontal_rule" },
  image: {
    node: "image",
    // A plain file-name alt (an attachment's stored name) is kept exactly as written, so it round-trips byte for byte.
    getAttrs: tok => ({
      src: tok.attrGet("src"),
      title: tok.attrGet("title") || null,
      alt: PlainAlt.test(tok.content || "") ? tok.content : (tok.children[0] && tok.children[0].content) || null,
    }),
  },
  hardbreak: { node: "hard_break" },
  em: { mark: "em" },
  strong: { mark: "strong" },
  s: { mark: "strikethrough" },
  link: { mark: "link", getAttrs: (tok, tokens, i) => linkAttrs(tok, tokens, i) },
  link_definition: { block: "link_definition", getAttrs: tok => ({ tight: tok.meta.tight === true }), noCloseToken: true },
  code_inline: { mark: "code", noCloseToken: true },
  tag: { node: "tag", getAttrs: tok => ({ raw: tok.content, tag: tok.meta.tag }) },
  note_link: { node: "noteLink", getAttrs: tok => ({ raw: tok.content, target: tok.meta.target }) },
  mention: { node: "mention", getAttrs: tok => ({ raw: tok.content, name: tok.meta.name }) },
};

const parser = new MarkdownParser(schema, tokenizer, tokenSpec);

// Job 602: a task item is written with its Logseq keyword (a global one with "G" in front); only a carried item keeps
// its box "[>]", which has no keyword.
function taskPrefix(item) {
  if (item.attrs.checked === null) {
    return "";
  }
  if (item.attrs.kind === "carry" && !item.attrs.checked) {
    return "[>] ";
  }
  const keyword = item.attrs.checked ? "DONE" : item.attrs.now ? "NOW" : "LATER";
  return (item.attrs.kind === "global" ? "G" : "") + keyword + " ";
}

const base = defaultMarkdownSerializer.nodes;

const serializer = new MarkdownSerializer({
  blockquote: base.blockquote,
  // A fence keeps its character (``` or ~~~) and its length, made longer than any run of that character inside.
  code_block(state, node) {
    const char = node.attrs.fence[0] === "~" ? "~" : "`";
    const runs = node.textContent.match(char === "~" ? /~{3,}/g : /`{3,}/g) || [];
    let length = Math.max(3, node.attrs.fence.length);
    for (const run of runs) {
      length = Math.max(length, run.length + 1);
    }
    const fence = char.repeat(length);
    state.write(fence + (node.attrs.params || "") + "\n");
    state.text(node.textContent, false);
    state.write("\n");
    state.write(fence);
    state.closeBlock(node);
  },
  heading: base.heading,
  horizontal_rule(state, node) {
    state.write("---");
    state.closeBlock(node);
  },
  // Every bullet is written "- ", except a pro's: "- + x" keeps its "+" while its list starts a bullet (job 1110).
  bullet_list(state, node, parent, index) {
    const pro = node.attrs.side === "pro" && index === 0 && parent.type === schema.nodes.list_item;
    state.renderList(node, "  ", i => (pro ? "+ " : "- ") + taskPrefix(node.child(i)));
  },
  ordered_list(state, node) {
    const start = node.attrs.order;
    const width = String(start + node.childCount - 1).length;
    const space = state.repeat(" ", width + 2);
    state.renderList(node, space, i => {
      const n = String(start + i);
      return state.repeat(" ", width - n.length) + n + ". " + taskPrefix(node.child(i));
    });
  },
  list_item: base.list_item,
  paragraph: base.paragraph,
  image(state, node) {
    const alt = node.attrs.alt || "";
    // The alt text is written as is, like any text (job 290): the parser keeps its escapes.
    state.write("![" + alt + "](" + node.attrs.src.replace(/[\(\)]/g, "\\$&")
      + (node.attrs.title ? " \"" + node.attrs.title.replace(/"/g, "\\\"") + "\"" : "") + ")");
  },
  hard_break: base.hard_break,
  // Job 977: a definition is written as its text (its source, or what the user made of it), never escaped; a tight
  // one gets no blank line before the next block.
  link_definition(state, node, parent, index) {
    state.text(node.textContent, false);
    if (node.attrs.tight && index < parent.childCount - 1) {
      state.ensureNewLine();
    } else {
      state.closeBlock(node);
    }
  },
  tag(state, node) {
    state.write(node.attrs.raw);
  },
  noteLink(state, node) {
    state.write(node.attrs.raw);
  },
  mention(state, node) {
    state.write(node.attrs.raw);
  },
  // Text is written as is, never escaped here (job 290): writtenDoc has added the backslashes a lone backtick needs.
  text(state, node) {
    state.text(node.text, false);
  },
}, {
  em: { open: "*", close: "*", mixable: true, expelEnclosingWhitespace: true },
  strong: { open: "**", close: "**", mixable: true, expelEnclosingWhitespace: true },
  strikethrough: { open: "~~", close: "~~", mixable: true, expelEnclosingWhitespace: true },
  // A link that changed since it was parsed (or has no source) is rebuilt as [text](dest), dest as it was written
  // (job 354): no autolink form, no backslash added. A changed reference link (job 977) keeps its reference:
  // [text][ref], ref the label as written.
  link: {
    open: "[",
    close(state, mark) {
      if (typeof mark.attrs.ref === "string") {
        return "][" + mark.attrs.ref + "]";
      }
      return "](" + (typeof mark.attrs.dest === "string" ? mark.attrs.dest : destination(mark.attrs.href, mark.attrs.title)) + ")";
    },
  },
  code: defaultMarkdownSerializer.marks.code,
});

/** Parses note text (\n line endings) into a document, without the backslashes that serialize adds (job 1122). */
export function parse(markdown) {
  const doc = changeLoneTicks(parser.parse(markdown), true);
  const trailingNewline = markdown.length === 0 || markdown.endsWith("\n");
  return trailingNewline ? doc : schema.topNodeType.create({ trailingNewline: false }, doc.content);
}

/**
 * Job 683: the 0-based source line each textblock of parse(markdown) starts on, in document order: every paragraph,
 * heading, code block and link definition (job 977), plus the empty paragraph that fills an empty list item or blockquote.
 */
export function textblockLines(markdown) {
  const tokens = tokenizer.parse(markdown, {});
  const lines = [];
  for (let i = 0; i < tokens.length; i++) {
    const token = tokens[i];
    const next = tokens[i + 1];
    const block = token.type === "paragraph_open" || token.type === "heading_open"
      || token.type === "code_block" || token.type === "fence" || token.type === "link_definition";
    const filled = (token.type === "list_item_open" || token.type === "blockquote_open")
      && next !== undefined && next.nesting === -1;
    if ((block || filled) && token.map) {
      lines.push(token.map[0]);
    }
  }
  return lines;
}

// The serializer that also collects, for blockEnds, the line its output has reached after each textblock (options.ends).
// The newlines are counted from the last block on, so a long note is read once.
const endsSerializer = new MarkdownSerializer(Object.fromEntries(Object.entries(serializer.nodes).map(([name, write]) => [
  name,
  !schema.nodes[name].isTextblock ? write : (state, node, parent, index) => {
    write(state, node, parent, index);
    const reached = state.options.reached;
    for (let at = state.out.indexOf("\n", reached.length); at >= 0; at = state.out.indexOf("\n", at + 1)) {
      reached.line++;
    }
    reached.length = state.out.length;
    // A tight link definition has already written the newline after it.
    state.options.ends.push(name === "link_definition" && state.out.endsWith("\n") ? reached.line - 1 : reached.line);
  },
])), serializer.marks);

/**
 * Job 1102: the 0-based line of serialize(doc) each textblock of doc ends on, in document order. Unlike textblockLines
 * it needs no second parse, so it also holds for a document whose Markdown would be read as other blocks. An empty
 * paragraph writes nothing at top level; it gets the line reached before it.
 */
export function blockEnds(doc) {
  const ends = [];
  endsSerializer.serialize(writtenDoc(doc), { ends, reached: { length: 0, line: 0 } });
  return ends;
}

/** Writes a document back as Markdown. */
export function serialize(doc) {
  const out = serializer.serialize(writtenDoc(doc));
  return out.length > 0 && doc.attrs.trailingNewline ? out + "\n" : out;
}

// The first line when it is the note's own title: "# " (an ATX level-1 heading), then text that, trimmed, equals the
// name, its last segment or its shown title (meetingTitle) ignoring case. NoteTitleLine.cs is the same rule.
const TitleLine = /^# ([^\n]*)(?:\n|$)/;
// Blank lines (spaces and tabs only) straight after the title line.
const BlankLines = /^(?:[ \t]*\n)*/;

const DaysInMonth = [31, 28, 31, 30, 31, 30, 31, 31, 30, 31, 30, 31];

// MeetingNote.ShownTitle (job 1065) of a lower-cased name: "<title> yyyy-mm-dd" for exactly "meetings/<title>/<date>"
// with a non-empty title and a real date; "" for any other name.
function meetingTitle(name) {
  const parts = name.split("/");
  const date = parts.length === 3 ? /^(\d{4})-(\d{2})-(\d{2})$/.exec(parts[2]) : null;
  if (!date || parts[0] !== "meetings" || parts[1].length === 0) {
    return "";
  }
  const [year, month, day] = date.slice(1).map(Number);
  const leap = year % 4 === 0 && (year % 100 !== 0 || year % 400 === 0);
  const days = month === 2 && leap ? 29 : DaysInMonth[month - 1];
  return year > 0 && days !== undefined && day > 0 && day <= days ? parts[1] + " " + parts[2] : "";
}

function titleSplit(markdown, name) {
  if (typeof markdown !== "string" || typeof name !== "string" || name.length === 0) {
    return { head: "", body: markdown };
  }
  const line = TitleLine.exec(markdown);
  if (!line) {
    return { head: "", body: markdown };
  }
  const text = line[1].trim().toLowerCase();
  const full = name.trim().toLowerCase();
  const last = full.slice(full.lastIndexOf("/") + 1).trim();
  if (text.length === 0 || (text !== full && text !== last && text !== meetingTitle(full))) {
    return { head: "", body: markdown };
  }
  let end = line[0].length;
  if (markdown[end - 1] === "\n") {
    end += BlankLines.exec(markdown.slice(end))[0].length;
  }
  return { head: markdown.slice(0, end), body: markdown.slice(end) };
}

/**
 * Splits note text into the hidden title (head: the first line "# <name>" or, for a meeting note, "# <title> <date>"
 * with its newline and the blank lines after it, or "") and the body the editor shows. head + body is always the
 * input. Returns { head, body } as JSON.
 */
export function splitTitle(markdown, name) {
  return JSON.stringify(titleSplit(markdown, name));
}

/** The editor's whole text: the hidden head, then the body; a head without a newline gets a blank line first. */
export function joinTitle(head, body) {
  if (head.length > 0 && !head.endsWith("\n") && body.length > 0) {
    return head + "\n\n" + body;
  }
  return head + body;
}

// AttributeParser.KeyEnd: the length of the key at the start of line (a letter, then letters, digits, "-" or "_",
// tested per UTF-16 unit); 0 when it doesn't start with a letter.
function keyEnd(line) {
  if (!isLetter(line[0])) {
    return 0;
  }
  let end = 1;
  while (end < line.length && isTagChar(line[end])) {
    end++;
  }
  return end;
}

// The key length of an attribute-shaped line (a column-0 key of at most 50 chars directly followed by "::", any
// value), or 0.
function attributeKeyEnd(line) {
  const end = keyEnd(line);
  return end > 0 && end <= MaxTagLength && line.startsWith("::", end) ? end : 0;
}

// .NET's string.Trim (char.IsWhiteSpace at both ends).
function netTrim(text) {
  let start = 0;
  let end = text.length;
  while (start < end && isNetWhite(text[start])) {
    start++;
  }
  while (end > start && isNetWhite(text[end - 1])) {
    end--;
  }
  return text.slice(start, end);
}

// The lines of text, each with its "\n" (the last one may have none).
function rawLines(text) {
  const lines = [];
  let pos = 0;
  while (pos < text.length) {
    const nl = text.indexOf("\n", pos);
    const end = nl < 0 ? text.length : nl + 1;
    lines.push(text.slice(pos, end));
    pos = end;
  }
  return lines;
}

// A line without its line ending ("\n" or "\r\n").
function lineText(raw) {
  return raw.replace(/\r?\n$/, "");
}

const BlankLine = /^[ \t]*\r?\n?$/;

/**
 * Splits the body (the text after the hidden title head) into the attribute block (attrs: the run of attribute-shaped
 * lines from its first line on, plus the blank lines straight after it; "" when the first line is not one) and the
 * rest. attrs + body is always the input.
 */
export function attributeSplit(body) {
  if (typeof body !== "string") {
    return { attrs: "", body };
  }
  const lines = rawLines(body);
  let count = 0;
  let length = 0;
  while (count < lines.length && attributeKeyEnd(lineText(lines[count])) > 0) {
    length += lines[count].length;
    count++;
  }
  if (count === 0) {
    return { attrs: "", body };
  }
  for (let i = count; i < lines.length && BlankLine.test(lines[i]); i++) {
    length += lines[i].length;
  }
  return { attrs: body.slice(0, length), body: body.slice(length) };
}

// The rows of an attribute block: each attribute line's raw text (line ending included), key as written and value
// trimmed; and the trailing blank lines.
function attributeBlockRows(attrs) {
  const rows = [];
  let length = 0;
  for (const raw of rawLines(attrs)) {
    const text = lineText(raw);
    const end = attributeKeyEnd(text);
    if (end === 0) {
      break;
    }
    rows.push({ raw, key: text.slice(0, end), value: netTrim(text.slice(end + 2)) });
    length += raw.length;
  }
  return { rows, trailing: attrs.slice(length) };
}

/** The rows of an attribute block as JSON [{ key, value }]: key as written, value trimmed. */
export function attributeBlockRowsJson(attrs) {
  return JSON.stringify(attributeBlockRows(attrs).rows.map(row => ({ key: row.key, value: row.value })));
}

/** The note's attribute block (see attributeSplit) as JSON [{ key, value }]: key as written, value trimmed; no DOM. */
export function attributeRows(markdown, name) {
  const { body } = titleSplit(markdown, name);
  return attributeBlockRowsJson(attributeSplit(typeof body === "string" ? body : "").attrs);
}

// A key or value from outside with every control character (and the Unicode line and paragraph separators) as a
// space, so an edit can never add a line.
function oneLine(text) {
  let out = "";
  for (const c of text) {
    out += c.length === 1 && (isControl(c) || c === "\u2028" || c === "\u2029") ? " " : c;
  }
  return out;
}

const MaxEdits = 1000;

/**
 * The attribute block attrs after editsJson ([{ line, key, value }] in the new order; line is the original row index
 * or -1 for a new row). A row whose key and value are unchanged keeps its raw bytes; a changed or new one is written
 * "key:: value" ("key::" when the value is empty) with the block's line ending. New rows go after the last row, before
 * the trailing blank lines; an empty list removes the block. A new block (attrs empty: the note had no rows) uses "\n"
 * and ends with one blank line, so the body after it stays its own paragraph. Returns null, changing nothing, for malformed edits
 * (not an array, a line out of range, a key or value that isn't a string, a key that is no attribute key).
 */
export function editAttributes(attrs, editsJson) {
  if (typeof attrs !== "string" || typeof editsJson !== "string") {
    return null;
  }
  let edits;
  try {
    edits = JSON.parse(editsJson);
  } catch {
    return null;
  }
  if (!Array.isArray(edits) || edits.length > MaxEdits) {
    return null;
  }
  const { rows, trailing } = attributeBlockRows(attrs);
  if (edits.length === 0) {
    return "";
  }
  const first = rows.length > 0 ? rows[0].raw : "";
  const eol = first.endsWith("\r\n") ? "\r\n" : "\n";
  const lines = [];
  for (const edit of edits) {
    if (edit === null || typeof edit !== "object" || !Number.isInteger(edit.line) || edit.line < -1
      || edit.line >= rows.length || typeof edit.key !== "string" || typeof edit.value !== "string") {
      return null;
    }
    const row = edit.line >= 0 ? rows[edit.line] : null;
    if (row !== null && row.key === edit.key && row.value === edit.value) {
      lines.push(row.raw);
      continue;
    }
    const key = oneLine(edit.key);
    const value = netTrim(oneLine(edit.value));
    if (key.length === 0 || attributeKeyEnd(key + "::") !== key.length) {
      return null;
    }
    const text = value.length > 0 ? key + ":: " + value : key + "::";
    // A changed row keeps having no line ending when it had none (the block ended the file).
    lines.push(row !== null && !row.raw.endsWith("\n") ? text : text + eol);
  }
  let out = "";
  for (const line of lines) {
    if (out.length > 0 && !out.endsWith("\n")) {
      out += eol;
    }
    out += line;
  }
  if (trailing.length > 0 && !out.endsWith("\n")) {
    out += eol;
  }
  if (attrs.length === 0 && out.length > 0) {
    out += eol;
  }
  return out + trailing;
}

/** The text after opening and saving without an edit (with a name: the title line is kept as it is). */
export function roundTrip(markdown, name) {
  const { head, body } = titleSplit(markdown, name);
  const { attrs, body: rest } = attributeSplit(body);
  return joinTitle(head, attrs + serialize(parse(rest)));
}

/**
 * Test hook (job 977): the markdown after the text of the first link of markdown (document order) is replaced by text,
 * keeping the link mark and the marks around it, as a rename in the editor does. DOM-free.
 */
export function renamedLinkMarkdown(markdown, text) {
  const doc = parse(String(markdown));
  let found = null;
  doc.descendants((node, pos) => {
    if (found === null && node.isTextblock) {
      let offset = pos + 1;
      node.forEach(child => {
        const link = child.marks.find(m => m.type === schema.marks.link);
        if (found === null && link) {
          found = { link, from: offset, to: offset, marks: child.marks };
        }
        if (found !== null && found.to === offset && found.link.isInSet(child.marks)) {
          found.to = offset + child.nodeSize;
        }
        offset += child.nodeSize;
      });
    }
    return found === null;
  });
  if (found === null) {
    throw new Error("No link in the markdown.");
  }
  const inner = (found.link.attrs.inner || "").split(",");
  const marks = found.marks.filter(m => m.type === schema.marks.link || !inner.includes(m.type.name));
  return serialize(doc.replace(found.from, found.to, new Slice(Fragment.from(schema.text(String(text), marks)), 0, 0)));
}

/** True when opening and saving without an edit gives the same text back. */
export function isLossless(markdown, name) {
  return roundTrip(markdown, name) === markdown;
}

/**
 * The tags (normalized, distinct), link targets (distinct ignoring case) and mentioned people (distinct ignoring case,
 * first spelling kept) the editor finds, as JSON.
 */
export function inlineNodes(markdown) {
  const tags = [];
  const links = [];
  const mentions = [];
  const seenLinks = new Set();
  const seenMentions = new Set();
  parse(markdown).descendants(node => {
    if (node.type.name === "tag" && !tags.includes(node.attrs.tag)) {
      tags.push(node.attrs.tag);
    } else if (node.type.name === "noteLink" && !seenLinks.has(lowerInvariant(node.attrs.target))) {
      seenLinks.add(lowerInvariant(node.attrs.target));
      links.push(node.attrs.target);
    } else if (node.type.name === "mention" && !seenMentions.has(lowerInvariant(node.attrs.name))) {
      seenMentions.add(lowerInvariant(node.attrs.name));
      mentions.push(node.attrs.name);
    }
    return true;
  });
  return JSON.stringify({ tags, links, mentions });
}

/** The parsed document as JSON. */
export function docJson(markdown) {
  return JSON.stringify(parse(markdown).toJSON());
}

// The atoms that show their raw text in a heading: tags, note links and mentions.
const chipKinds = new Set(["tag", "noteLink", "mention"]);

/**
 * The headings of doc in document order, as [{ level, text }]: text is the heading's text nodes and each chip's raw
 * text (marks dropped, a line break as a space), trimmed. Empty headings are kept, so an index always names the same
 * heading the editor shows.
 */
export function headingList(doc) {
  const list = [];
  doc.descendants(node => {
    if (node.type.name !== "heading") {
      return true;
    }
    let text = "";
    node.descendants(child => {
      if (child.isText) {
        text += child.text;
      } else if (chipKinds.has(child.type.name)) {
        text += child.attrs.raw;
      } else if (child.type.name === "hard_break") {
        text += " ";
      }
      return true;
    });
    list.push({ level: node.attrs.level, text: text.trim() });
    return false;
  });
  return list;
}

/** The headings of the note body (the hidden title line left out), as JSON [{ level, text }]; needs no page. */
export function outline(markdown, name) {
  const { body } = titleSplit(markdown, name);
  return JSON.stringify(headingList(parse(attributeSplit(typeof body === "string" ? body : "").body)));
}

// ---- Job 584: outline notes ----

/** The document an outline note with an empty body opens as: one bullet list holding one empty bullet. */
export function emptyOutline() {
  return schema.topNodeType.create(null, schema.nodes.bullet_list.create(null,
    schema.nodes.list_item.create(null, schema.nodes.paragraph.create())));
}

// True when doc is exactly emptyOutline(): one plain bullet whose only content is an empty paragraph.
function isEmptyOutline(doc) {
  if (doc.childCount !== 1 || doc.firstChild.type !== schema.nodes.bullet_list || doc.firstChild.childCount !== 1) {
    return false;
  }
  const item = doc.firstChild.firstChild;
  return item.attrs.checked === null && item.childCount === 1
    && item.firstChild.type === schema.nodes.paragraph && item.firstChild.content.size === 0;
}

/** An outline note's document as Markdown: serialize, except that the one empty bullet of an empty note is "". */
export function serializeOutline(doc) {
  return isEmptyOutline(doc) ? "" : serialize(doc);
}

/**
 * True when the body of markdown (after the hidden title of name and the attribute block) is empty, or is exactly one
 * bullet list at top level that comes back byte for byte when opened and saved. False for anything else at top level
 * (a heading, a paragraph, a second list, an ordered list). An outline note opens in outline mode only when it is true.
 */
export function isOutlineBody(markdown, name) {
  if (typeof markdown !== "string") {
    return false;
  }
  const { body } = titleSplit(markdown, name);
  const rest = attributeSplit(body).body;
  if (rest.length === 0) {
    return true;
  }
  const doc = parse(rest);
  return doc.childCount === 1 && doc.firstChild.type === schema.nodes.bullet_list && serialize(doc) === rest;
}

// ---- Job 970: the old escape cleanup ----

/** The most candidate escapes one oldEscapeCleanupJson call checks; the rest stay and the answer says capped. */
export const MaxEscapeChecks = 2000;

// The escape-reading markdown-it: the bundle's rules without keep_escapes, so \* reads as * and &amp; as &. Its
// escape_log rule (right before markdown-it's escape rule) records, while env.escapeLog is set, each backslash the
// escape rule is about to read as an escape before ASCII punctuation other than |, as { block, pos } (the inline token
// whose content holds it and its index there). Escapes in an image's alt text are parsed from another string and are
// not recorded; code spans, autolinks, [[note links]], tags and mentions are consumed by their own rules first.
const escMd = bundleMarkdownIt(false);
const EscapablePunct = /^[!-\/:-@\[-`{-~]$/;

escMd.inline.ruler.before("escape", "escape_log", (state, silent) => {
  const env = state.env;
  if (!silent && env && env.escapeLog && env.escapeBlock && state.src === env.escapeBlock.content
    && state.src[state.pos] === "\\" && state.pos + 1 < state.posMax) {
    const next = state.src[state.pos + 1];
    if (next !== "|" && EscapablePunct.test(next)) {
      env.escapeLog.push({ block: env.escapeBlock, pos: state.pos });
    }
  }
  return false;
});

escMd.core.ruler.at("inline", state => {
  for (const token of state.tokens) {
    if (token.type === "inline") {
      if (state.env && state.env.escapeLog) {
        state.env.escapeBlock = token;
      }
      state.md.inline.parse(token.content, state.md, state.env, token.children);
    }
  }
});

const escTokenizer = { parse: (text, env) => listTightness(tidy(escMd.parse(text, env)), text) };
const escParser = new MarkdownParser(schema, escTokenizer, tokenSpec);

// The escape-reading parse of note text: as parse, but escapes and entities read.
function escapesRead(markdown) {
  const doc = escParser.parse(markdown);
  const trailingNewline = markdown.length === 0 || markdown.endsWith("\n");
  return trailingNewline ? doc : schema.topNodeType.create({ trailingNewline: false }, doc.content);
}

/** Test hook: the escape-reading parse of markdown as JSON (what "renders the same" compares). */
export function escapesReadDocJson(markdown) {
  return JSON.stringify(escapesRead(markdown).toJSON());
}

// The offset in the text of each line's start.
function lineStarts(text) {
  const starts = [0];
  for (let i = text.indexOf("\n"); i >= 0; i = text.indexOf("\n", i + 1)) {
    starts.push(i + 1);
  }
  return starts;
}

// The candidate escapes of markdown: the text offsets of the backslashes markdown-it reads as an escape before ASCII
// punctuation other than |, in inline text, in source order. A recorded position is mapped back to the source through
// the inline token's line map: each content line is its source line without the container prefix (leading spaces and
// tabs of the content line are skipped, as markdown-it may expand a tab there). A position that does not map onto a
// backslash in the source is dropped.
function escapeCandidates(markdown) {
  const env = { escapeLog: [], escapeBlock: null };
  escMd.parse(markdown, env);
  const starts = lineStarts(markdown);
  const lineAt = n => markdown.slice(starts[n], n + 1 < starts.length ? starts[n + 1] - 1 : markdown.length);
  const found = new Set();
  for (const { block, pos } of env.escapeLog) {
    if (!block.map) {
      continue;
    }
    const content = block.content;
    const k = content.slice(0, pos).split("\n").length - 1;
    const contentLineStart = content.lastIndexOf("\n", pos - 1) + 1;
    const contentLineEnd = content.indexOf("\n", pos);
    const contentLine = content.slice(contentLineStart, contentLineEnd < 0 ? content.length : contentLineEnd);
    const lead = contentLine.length - contentLine.replace(/^[ \t]+/, "").length;
    const core = contentLine.slice(lead);
    const n = block.map[0] + k;
    if (n >= starts.length || pos - contentLineStart < lead) {
      continue;
    }
    const source = lineAt(n);
    const off = source.indexOf(core);
    if (off < 0) {
      continue;
    }
    const at = starts[n] + off + (pos - contentLineStart - lead);
    if (markdown[at] === "\\" && markdown[at + 1] === content[pos + 1]) {
      found.add(at);
    }
  }
  return [...found].sort((a, b) => a - b);
}

// The text without the characters at the given offsets (ascending).
function withoutAt(text, offsets) {
  let out = "";
  let from = 0;
  for (const at of offsets) {
    out += text.slice(from, at);
    from = at + 1;
  }
  return out + text.slice(from);
}

// The [first, end) source lines of the top-level block of the escape-reading parse that holds each line, by line.
function topBlockLines(markdown) {
  const tokens = escMd.parse(markdown, {});
  const ranges = new Map();
  for (const token of tokens) {
    if (token.level === 0 && token.map && token.nesting !== -1) {
      for (let n = token.map[0]; n < token.map[1]; n++) {
        ranges.set(n, token.map);
      }
    }
  }
  return ranges;
}

/**
 * Job 970: removes the backslash escapes the old editor saved (before job 290) where the note doesn't need them. Each
 * candidate (escapeCandidates) is tried in source order and removed only when the escape-reading parse of the text with
 * it removed (and the removals kept so far) equals that parse of the original (Node.eq); at most MaxEscapeChecks are
 * tried. A quick check first parses only the top-level block that holds the candidate: when that already differs, the
 * escape stays without a whole-note parse. Only backslashes are removed, never another character, so entities and
 * code stay byte for byte. Returns { text, removed, lines: [{ line, before, after }], capped } as JSON: line is
 * 1-based, before and after the whole source line (a trailing \r dropped).
 */
export function oldEscapeCleanupJson(markdown) {
  const original = escapesRead(markdown);
  const candidates = escapeCandidates(markdown);
  const ranges = topBlockLines(markdown);
  const starts = lineStarts(markdown);
  const lineOf = at => {
    let lo = 0;
    let hi = starts.length - 1;
    while (lo < hi) {
      const mid = (lo + hi + 1) >> 1;
      if (starts[mid] <= at) {
        lo = mid;
      } else {
        hi = mid - 1;
      }
    }
    return lo;
  };
  const removed = [];
  // How many kept removals lie before the original offset at (removed is ascending).
  const removedBefore = at => {
    let count = removed.length;
    while (count > 0 && removed[count - 1] >= at) {
      count--;
    }
    return count;
  };
  let current = markdown;
  let capped = false;
  let checks = 0;
  for (const at of candidates) {
    if (checks >= MaxEscapeChecks) {
      capped = true;
      break;
    }
    checks++;
    const shifted = at - removed.length;
    const range = ranges.get(lineOf(at));
    if (range) {
      const from = starts[range[0]] - removedBefore(starts[range[0]]);
      const to = range[1] < starts.length ? starts[range[1]] - removed.length : current.length;
      const local = current.slice(from, to);
      if (!escapesRead(withoutAt(local, [shifted - from])).eq(escapesRead(local))) {
        continue;
      }
    }
    const trial = withoutAt(current, [shifted]);
    if (escapesRead(trial).eq(original)) {
      removed.push(at);
      current = trial;
    }
  }
  const text = current;
  const beforeLines = markdown.split("\n");
  const afterLines = text.split("\n");
  const lines = [];
  for (let n = 0; n < beforeLines.length; n++) {
    if (beforeLines[n] !== afterLines[n]) {
      lines.push({ line: n + 1, before: beforeLines[n].replace(/\r$/, ""), after: afterLines[n].replace(/\r$/, "") });
    }
  }
  return JSON.stringify({ text, removed: removed.length, lines, capped });
}
