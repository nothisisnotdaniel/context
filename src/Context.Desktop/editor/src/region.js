// The middle column's scroll place (job 804): Main keeps it when the Decisions view opens over a note and gives it back
// when the view closes. Each of these functions takes an element inside the column (or the column itself,
// .current-region). The editor's pickers stay between the column's side edges (job 1076, pickerLeft).

// The .current-region around el (or el itself), or null when there is none.
export function regionOf(el) {
  if (!el || typeof el !== "object") {
    return null;
  }
  if (typeof el.closest === "function") {
    const found = el.closest(".current-region");
    if (found) {
      return found;
    }
  }
  return null;
}

/** The scroll top of the .current-region around el, in CSS pixels; 0 when there is none. */
export function regionScrollTop(el) {
  const region = regionOf(el);
  if (!region) {
    return 0;
  }
  const top = region.scrollTop;
  return typeof top === "number" && Number.isFinite(top) && top >= 0 ? top : 0;
}

/** Sets the scroll top of the .current-region around el; a non-finite or negative top, or no region, does nothing. */
export function setRegionScrollTop(el, top) {
  if (typeof top !== "number" || !Number.isFinite(top) || top < 0) {
    return;
  }
  const region = regionOf(el);
  if (region) {
    region.scrollTop = top;
  }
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
