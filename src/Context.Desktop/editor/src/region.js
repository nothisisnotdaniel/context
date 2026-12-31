// The scroll place of the middle column (job 804), or of one pane while the view is split (job 1144): Main keeps it when
// the Decisions view opens over a note and gives it back when the view closes. Each of these functions takes an element
// inside the scroller (or the scroller itself). The editor's pickers stay between the scroller's side edges (job 1076,
// pickerLeft).

// What scrolls around el (or el itself): its split pane (.note-pane), else the column (.current-region); null when there
// is neither.
export function regionOf(el) {
  if (!el || typeof el !== "object") {
    return null;
  }
  if (typeof el.closest === "function") {
    return el.closest(".note-pane") || el.closest(".current-region") || null;
  }
  return null;
}

/** The scroll top of the scroller around el, in CSS pixels; 0 when there is none. */
export function regionScrollTop(el) {
  const region = regionOf(el);
  if (!region) {
    return 0;
  }
  const top = region.scrollTop;
  return typeof top === "number" && Number.isFinite(top) && top >= 0 ? top : 0;
}

/** Sets the scroll top of the scroller around el; a non-finite or negative top, or no region, does nothing. */
export function setRegionScrollTop(el, top) {
  if (typeof top !== "number" || !Number.isFinite(top) || top < 0) {
    return;
  }
  const region = regionOf(el);
  if (region) {
    region.scrollTop = top;
  }
}

/** Whether no element of the page holds the focus, as after the focused one was removed. */
export function focusLost() {
  const active = document.activeElement;
  return !active || active === document.body || active.isConnected === false;
}

/**
 * A picker's left, in CSS pixels from the box it is placed from (its offsetParent). caret, box and region.left are the
 * page's x of the caret, of that box and of the region's inner left edge; width is the picker's and region.width the
 * region's inner width. A picker that fits stays at the caret, else it moves left just enough to end at the region's
 * right edge, never past its left one. The region is the limit, not the box: a split pane can be narrower than a
 * picker. Without a region (null) it stays at the caret.
 */
export function pickerLeft(caret, width, box, region) {
  const left = region ? Math.max(region.left, Math.min(caret, region.left + region.width - width)) : caret;
  return left - box;
}
