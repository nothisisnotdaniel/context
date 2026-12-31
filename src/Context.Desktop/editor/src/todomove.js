// Moving todos (job 599): the move picker's pure rules and the save's line removal, so the tests run them without a
// page. .NET (TodoMoveMarker) reads the marker when the note saves; this file only helps typing it.

import { isEscaped } from "./markdown.js";

export const Open = "[=>";
export const MaxMoveRows = 20;
export const MaxQueryLength = 200;
export const NoMoveMatchText = "No matching pages.";
const MaxMoves = 20;
const MaxChildLines = 200;

function isControl(c) {
  const code = c.charCodeAt(0);
  return code < 0x20 || (code >= 0x7f && code < 0xa0);
}

// Whether index lies inside a matched code span (backtick runs of equal length) of line. An escaped backtick opens none;
// the rest of its run still can (job 1122).
function inCode(line, index) {
  let i = 0;
  while (i < line.length && i <= index) {
    if (line[i] !== "`" || isEscaped(line, i)) {
      i++;
      continue;
    }
    let run = i;
    while (run < line.length && line[run] === "`") {
      run++;
    }
    const size = run - i;
    let close = -1;
    let j = run;
    while (j < line.length) {
      if (line[j] !== "`") {
        j++;
        continue;
      }
      let end = j;
      while (end < line.length && line[end] === "`") {
        end++;
      }
      if (end - j === size) {
        close = end;
        break;
      }
      j = end;
    }
    if (close < 0) {
      i = run;
      continue;
    }
    if (index < close) {
      return true;
    }
    i = close;
  }
  return false;
}

/**
 * The marker being typed in text (a task item's text before the cursor, pos its length or less): the last "[=>"
 * before pos, preceded by whitespace and not inside a code span, with the typed query after it up to pos (no "[",
 * "]" or control char, spaces allowed, at most MaxQueryLength), as { start, query }; null when there is none.
 */
export function moveQuery(text, pos) {
  const all = String(text);
  const at = Math.max(0, Math.min(Number(pos) || 0, all.length));
  const before = all.slice(0, at);
  const start = before.lastIndexOf(Open);
  if (start <= 0 || !/\s/.test(before[start - 1])) {
    return null;
  }
  const query = before.slice(start + Open.length);
  if (query.length > MaxQueryLength || [...query].some(c => c === "[" || c === "]" || c === "\n" || isControl(c))) {
    return null;
  }
  return inCode(before, start) ? null : { start, query };
}

/**
 * The picker rows for the targets .NET sent (an array of names, in its order) and the query: those containing it
 * (trimmed, ignoring case), one line each, at most MaxMoveRows, as { text, name, selectable: true }; with none, the
 * one row { text: NoMoveMatchText, name: null, selectable: false }.
 */
export function moveRows(targets, query) {
  const q = typeof query === "string" ? query.trim().toLowerCase() : "";
  const rows = [];
  for (const name of Array.isArray(targets) ? targets : []) {
    if (rows.length >= MaxMoveRows) {
      break;
    }
    if (typeof name !== "string" || name.length === 0 || name.length > MaxQueryLength
      || [...name].some(c => c === "[" || c === "]" || isControl(c))) {
      continue;
    }
    if (q.length === 0 || name.toLowerCase().includes(q)) {
      rows.push({ text: name, name, selectable: true });
    }
  }
  return rows.length > 0 ? rows : [{ text: NoMoveMatchText, name: null, selectable: false }];
}

/**
 * One key in the open picker. state is { rows, selected, from, to } (from..to: the typed query after "[=>"). ArrowUp
 * and ArrowDown give { action: "move", selected } (clamped); Enter or Tab on a selectable row give { action: "insert",
 * from, to, insert: "<name>] " }, on the no-match row { action: "none" }; Escape gives { action: "close" }; any other
 * key, space included (names may hold spaces), { action: "pass" }.
 */
export function moveKey(state, key) {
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
      return { action: "insert", from: state.from, to: state.to, insert: row.name + "] " };
    }
    case "Escape":
    case "Esc":
      return { action: "close" };
    default:
      return { action: "pass" };
  }
}

/** The picker popup's attributes. */
export function moveAttrs() {
  return { class: "todo-move-picker", role: "listbox", label: "Move to" };
}

/**
 * The moves of a save ({ lines: [[index, line, [child...]]...] }, job 685: the todo's block lines, outdented), checked:
 * null unless a short list of such rows, each with at most MaxChildLines children.
 */
export function readMoves(movesJson) {
  let moves;
  try {
    moves = JSON.parse(String(movesJson));
  } catch {
    return null;
  }
  if (!moves || typeof moves !== "object" || !Array.isArray(moves.lines) || moves.lines.length > MaxMoves) {
    return null;
  }
  for (const row of moves.lines) {
    if (!Array.isArray(row) || row.length !== 3 || !Number.isInteger(row[0]) || row[0] < 0 || typeof row[1] !== "string"
      || !Array.isArray(row[2]) || row[2].length > MaxChildLines || row[2].some(child => typeof child !== "string")) {
      return null;
    }
  }
  return moves.lines;
}

// A block line as the removal compares it: without its leading spaces and tabs and a trailing "\r".
function blockLine(line) {
  return line.replace(/\r$/, "").replace(/^[ \t]+/, "");
}

/**
 * markdown without the lines a save moved (movesJson, see readMoves): for each row the line equal to it (a "\r" at
 * its end ignored) nearest its index, each with its line end, then the lines right after it while they equal the
 * row's children in order (job 685; leading spaces and tabs and a trailing "\r" ignored, so a blank line matches a
 * blank child). The first child that differs and every line after it stay, so no text is lost. A row with no such
 * line is left out. Returns null for malformed moves.
 */
export function applyTodoMovesText(markdown, movesJson) {
  const rows = readMoves(movesJson);
  if (rows === null) {
    return null;
  }
  const lines = String(markdown).split("\n");
  const drop = new Set();
  for (const [index, raw, children] of rows) {
    let best = -1;
    for (let i = 0; i < lines.length; i++) {
      if (!drop.has(i) && lines[i].replace(/\r$/, "") === raw
        && (best < 0 || Math.abs(i - index) < Math.abs(best - index))) {
        best = i;
      }
    }
    if (best < 0) {
      continue;
    }
    drop.add(best);
    let next = best + 1;
    for (const child of children) {
      if (next >= lines.length || drop.has(next) || blockLine(lines[next]) !== blockLine(child)) {
        break;
      }
      drop.add(next);
      next++;
    }
  }
  return lines.filter((line, i) => !drop.has(i) || (i === lines.length - 1 && line.length === 0)).join("\n");
}
