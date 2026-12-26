// Work item references in the editor (job 1012), DOM-free: the same rule as .NET's WorkItemParser. A reference is
// "#" (or Azure DevOps' "AB#", AB in any case) at the start of the text or after whitespace, then 1 to 9 ASCII digits
// with a first digit 1-9, not directly followed by a letter, a digit, "-", "_" or "#". The caller hands in a text
// block's text with code runs and non-text nodes already replaced (U+FFFC), so nothing matches inside them.

export const maxDigits = 9;
export const maxItem = 999999999;
export const maxTipLength = 2000;

const letterOrDigit = /^[\p{L}\p{Nd}]$/u;
const whitespace = /^\s$/u;

function isAsciiDigit(ch) {
  return ch !== undefined && ch >= "0" && ch <= "9";
}

// Whether ch, right after a reference's digits, ends it wrongly (a letter, a digit, "-", "_" or "#").
function blocksEnd(ch) {
  return ch !== undefined && (letterOrDigit.test(ch) || ch === "-" || ch === "_" || ch === "#");
}

/**
 * The references in text as [{ from, to, item }], left to right: from is the token start (the A of AB#<n>, else the
 * #), to the index just after its last digit, item the number.
 */
export function findWorkItems(text) {
  const found = [];
  const line = String(text);
  let i = 0;
  while (i < line.length) {
    const c = line[i];
    const boundary = i === 0 || whitespace.test(line[i - 1]);
    let hash = -1;
    if (c === "#" && boundary) {
      hash = i;
    } else if ((c === "A" || c === "a") && boundary && i + 2 < line.length
      && (line[i + 1] === "B" || line[i + 1] === "b") && line[i + 2] === "#") {
      hash = i + 2;
    }
    if (hash < 0) {
      i++;
      continue;
    }
    const start = hash + 1;
    let end = start;
    while (end < line.length && isAsciiDigit(line[end])) {
      end++;
    }
    const digits = end - start;
    if (digits >= 1 && digits <= maxDigits && line[start] !== "0" && !blocksEnd(line[end])) {
      found.push({ from: i, to: end, item: Number(line.slice(start, end)) });
    }
    i = Math.max(end, hash + 1);
  }
  return found;
}

/** Whether value is a work item number: an integer from 1 to 999999999. */
export function isWorkItem(value) {
  return Number.isInteger(value) && value >= 1 && value <= maxItem;
}

/**
 * One tip as setWorkItemTip takes it ({ item, text, failed }), or null when it is not one: item a work item number,
 * text a string of at most maxTipLength chars, failed a boolean.
 */
export function readTip(item, text, failed) {
  if (!isWorkItem(item) || typeof text !== "string" || text.length > maxTipLength || typeof failed !== "boolean") {
    return null;
  }
  return { item, text, failed };
}
