// Table preview (job 692): the Markdown table one paragraph's source text holds, for the editor to draw while the
// cursor is elsewhere. DOM-free; the document and the saved Markdown never change by it.

// The most lines (header, delimiter row and body rows) and cells a previewed table may have.
const MaxLines = 501;
const MaxCells = 50;

// A delimiter row's cell after trimming: dashes with an optional colon at either end.
const delimiterCell = /^:?-+:?$/;

// The index of the first "|" in text at or after from that no backslash precedes, or -1.
function pipeAt(text, from) {
  for (let i = from; i < text.length; i++) {
    if (text[i] === "|" && (i === 0 || text[i - 1] !== "\\")) {
      return i;
    }
  }
  return -1;
}

// The cells of one table line: the outer pipes dropped, split on every pipe no backslash precedes, each cell trimmed
// and "\|" shown as "|".
function cells(line) {
  let text = line.trim();
  if (text.startsWith("|")) {
    text = text.slice(1);
  }
  if (text.endsWith("|") && !text.endsWith("\\|")) {
    text = text.slice(0, -1);
  }
  const parts = [];
  let start = 0;
  for (let at = pipeAt(text, 0); at !== -1; at = pipeAt(text, at + 1)) {
    parts.push(text.slice(start, at));
    start = at + 1;
  }
  parts.push(text.slice(start));
  return parts.map(part => part.trim().split("\\|").join("|"));
}

// The alignment a delimiter cell gives its column: "left", "center", "right" or null.
function alignment(cell) {
  const left = cell.startsWith(":");
  const right = cell.endsWith(":");
  if (left && right) {
    return "center";
  }
  if (left) {
    return "left";
  }
  return right ? "right" : null;
}

/**
 * The table a paragraph's source text holds, as { align, header, rows }, or null when it is none: 2 to 501 lines,
 * the first the header, the second the delimiter row (every cell ":?-+:?"), both with at least one "|" and the same
 * number of cells (1 to 50). Body rows are padded with "" or cut to the header's cell count.
 */
export function tableRows(text) {
  const lines = String(text).split("\n");
  if (lines.length < 2 || lines.length > MaxLines) {
    return null;
  }
  if (pipeAt(lines[0], 0) === -1 || pipeAt(lines[1], 0) === -1) {
    return null;
  }
  const header = cells(lines[0]);
  const delimiter = cells(lines[1]);
  if (header.length > MaxCells || header.length !== delimiter.length || !delimiter.every(cell => delimiterCell.test(cell))) {
    return null;
  }
  const rows = lines.slice(2).map(line => {
    const row = cells(line).slice(0, header.length);
    while (row.length < header.length) {
      row.push("");
    }
    return row;
  });
  return { align: delimiter.map(alignment), header, rows };
}
