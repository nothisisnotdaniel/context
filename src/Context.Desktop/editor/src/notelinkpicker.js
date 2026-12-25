// The [[ note link picker (job 957): its pure rules, so the tests run them without a page. view.js's noteLinkPicker
// asks .NET (NoteLinkPicks) for the names and inserts the picked one as a noteLink node, escaped as NoteLinkText.Escape.
import { escapeNoteLinkName } from "./markdown.js";

export const Open = "[[";
export const MaxNoteLinkRows = 20;
export const MaxQueryLength = 103;
export const NoNoteMatchText = "No matching notes.";

function isControl(c) {
  const code = c.charCodeAt(0);
  return code < 0x20 || (code >= 0x7f && code < 0xa0);
}

/**
 * The link being typed in text (a text block's text before the cursor, pos its length or less; an inline node is
 * U+FFFC): the last "[[" before pos, not right after "#" or "@", with the typed query after it up to pos (0 to
 * MaxQueryLength chars, no "[", "]", newline, control char or inline node), as { start, query }; null when there is
 * none. Code is checked by the caller.
 */
export function noteLinkQuery(text, pos) {
  const all = String(text);
  const at = Math.max(0, Math.min(Number(pos) || 0, all.length));
  const before = all.slice(0, at);
  const start = before.lastIndexOf(Open);
  if (start < 0 || (start > 0 && (before[start - 1] === "#" || before[start - 1] === "@"))) {
    return null;
  }
  const query = before.slice(start + Open.length);
  if (query.length > MaxQueryLength
    || [...query].some(c => c === "[" || c === "]" || c === "\n" || c === "\ufffc" || isControl(c))) {
    return null;
  }
  return { start, query };
}

/**
 * The picker rows for the names .NET sent (an array, in its order): one-line names only, at most MaxNoteLinkRows, as
 * { text, name, selectable: true }; with none, the one row { text: NoNoteMatchText, name: null, selectable: false }.
 * .NET already matched them against the query.
 */
export function noteLinkRows(names) {
  const rows = [];
  for (const name of Array.isArray(names) ? names : []) {
    if (rows.length >= MaxNoteLinkRows) {
      break;
    }
    if (typeof name !== "string" || name.trim().length === 0 || name.length > MaxQueryLength
      || [...name].some(c => isControl(c))) {
      continue;
    }
    rows.push({ text: name, name, selectable: true });
  }
  return rows.length > 0 ? rows : [{ text: NoNoteMatchText, name: null, selectable: false }];
}

/** The link picking name puts in place of the typed "[[<query>": { raw: "[[" + escaped name + "]]", target: name }. */
export function noteLinkPick(name) {
  return { raw: Open + escapeNoteLinkName(String(name)) + "]]", target: String(name) };
}

/**
 * One key in the open picker. state is { rows, selected, from, to } (from..to: the typed "[[<query>"). ArrowUp and
 * ArrowDown give { action: "move", selected } (clamped); Enter or Tab on a selectable row give { action: "insert",
 * from, to, raw, target } (noteLinkPick), on the no-match row { action: "none" }; Escape gives { action: "close" };
 * any other key { action: "pass" }.
 */
export function noteLinkKey(state, key) {
  const rows = state && Array.isArray(state.rows) ? state.rows : [];
  const last = Math.max(0, rows.length - 1);
  const selected = Math.max(0, Math.min(state && Number.isInteger(state.selected) ? state.selected : 0, last));
  switch (key) {
    case "ArrowDown":
      return { action: "move", selected: Math.min(selected + 1, last) };
    case "ArrowUp":
      return { action: "move", selected: Math.max(selected - 1, 0) };
    case "Enter":
    case "Tab": {
      const row = rows[selected];
      if (!row || !row.selectable || typeof row.name !== "string" || row.name.length === 0) {
        return { action: "none" };
      }
      return { action: "insert", from: state.from, to: state.to, ...noteLinkPick(row.name) };
    }
    case "Escape":
    case "Esc":
      return { action: "close" };
    default:
      return { action: "pass" };
  }
}

/** The picker popup's attributes: the decision picker's look. */
export function noteLinkAttrs() {
  return { class: "decision-picker", role: "listbox", label: "Notes", none: "decision-picker-none" };
}
