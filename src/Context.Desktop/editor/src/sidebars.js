// The sidebar widths (job 490): .NET calls setSidebars with the left and right width in CSS pixels at startup and on
// every resize. Each one that is an integer inside its side's bounds (kept equal to SidebarLayout in Context.Core) is
// set as --left-width / --right-width on the root element, which app.css builds the grid from; anything else is ignored.

const LeftMin = 160;
const LeftMax = 480;
const RightMin = 200;
const RightMax = 520;

function inRange(value, min, max) {
  return typeof value === "number" && Number.isInteger(value) && value >= min && value <= max;
}

/** Sets --left-width and --right-width (as "<n>px") on the root element; an invalid value leaves its variable alone. */
export function setSidebars(left, right) {
  const root = globalThis.document && globalThis.document.documentElement;
  if (!root || !root.style || typeof root.style.setProperty !== "function") {
    return;
  }
  if (inRange(left, LeftMin, LeftMax)) {
    root.style.setProperty("--left-width", `${left}px`);
  }
  if (inRange(right, RightMin, RightMax)) {
    root.style.setProperty("--right-width", `${right}px`);
  }
}

// The split view (job 806): .NET calls setSplit with the left pane's width in percent of the note area when a split
// opens or comes back and while its divider moves. An integer inside the bounds (kept equal to SplitLayout in
// Context.Core) is set as --split-left on the root element, which app.css builds the two panes from; anything else is
// ignored. splitBox gives the drag the note area's left edge and width in CSS pixels.

const SplitMin = 20;
const SplitMax = 80;

/** Sets --split-left (as "<n>%") on the root element; an invalid value leaves it alone. */
export function setSplit(percent) {
  const root = globalThis.document && globalThis.document.documentElement;
  if (!root || !root.style || typeof root.style.setProperty !== "function") {
    return;
  }
  if (inRange(percent, SplitMin, SplitMax)) {
    root.style.setProperty("--split-left", `${percent}%`);
  }
}

/** [left, width] of the split note area in CSS pixels, or [0, 0] when there is none. */
export function splitBox() {
  const doc = globalThis.document;
  const area = doc && typeof doc.querySelector === "function" ? doc.querySelector(".note-area.split") : null;
  if (!area || typeof area.getBoundingClientRect !== "function") {
    return [0, 0];
  }
  const box = area.getBoundingClientRect();
  return [box.left, box.width];
}
