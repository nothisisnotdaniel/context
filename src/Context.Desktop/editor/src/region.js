// The middle column's scroll place (job 804): Main keeps it when the Decisions view opens over a note and gives it back
// when the view closes. Each function takes an element inside the column (or the column itself, .current-region).

// The .current-region around el (or el itself), or null when there is none.
function regionOf(el) {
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
