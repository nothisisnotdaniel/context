// The app theme (job 341): .NET calls setTheme with "system", "light", "dark" or "cream" (job 575) at startup and after
// every change in Settings. "light", "dark" and "cream" set data-theme on the root element, which app.css keys its
// colour variables on; any other value removes it, so the page follows the OS through prefers-color-scheme again.
// Job 579: a custom theme passes its overrides too, { colours: {…}, cardColours: {…} }. They become one constructed
// stylesheet (adoptedStyleSheets, after app.css) keyed on the base theme's selectors; only the fixed keys with a
// #rrggbb value are kept, so no CSS can be injected. A call without overrides removes that stylesheet.
// Job 934: after both are applied, every call dispatches a "context-theme" CustomEvent on document, with detail
// { name } (the name as passed, no overrides), also when only the overrides change; the title bar script listens
// for it. A host without document.dispatchEvent or CustomEvent gets no event.

/** The colour keys a custom theme can set (the CSS variable without "--"). */
export const THEME_KEYS = [
  "background", "panel", "frame", "text", "sidebar-text", "todo-text", "grey", "line", "accent", "accent-strong",
  "on-accent", "selected-row", "tag-bg", "tag-text", "red", "yellow",
];

const COLOUR = /^#[0-9a-f]{6}$/;

// The selectors of each base theme's blocks in app.css, with the same weight, so the adopted sheet (later) wins.
// System has no data-theme; its selector matches the media block's weight, so it wins in both OS modes.
const FRAME_SELECTORS = {
  system: ':root:not([data-theme])',
  light: ':root[data-theme="light"]',
  dark: ':root[data-theme="dark"]',
  cream: ':root[data-theme="cream"]',
};
const CREAM_CARD_SELECTOR = ':root[data-theme="cream"] .current-region, :root[data-theme="cream"] .todos-region, '
  + ':root[data-theme="cream"] .dialog';
const CREAM_BAR_SELECTOR = ':root[data-theme="cream"] .layout.right-collapsed > .todos-region, '
  + ':root[data-theme="cream"] .top-bar';

// The adopted sheet this module made, so it is replaced or removed rather than added again.
let customSheet = null;

// The declarations of the valid keys of colours, in the fixed key order; "" when none.
function declarations(colours) {
  if (colours === null || typeof colours !== "object") {
    return "";
  }
  let text = "";
  for (const key of THEME_KEYS) {
    if (!Object.prototype.hasOwnProperty.call(colours, key)) {
      continue;
    }
    const value = colours[key];
    if (typeof value === "string" && COLOUR.test(value)) {
      text += ` --${key}: ${value};`;
    }
  }
  return text;
}

/**
 * The stylesheet text for a base theme name and its overrides; "" when there is nothing valid to set. Pure, so the
 * tests can check it.
 */
export function themeCss(name, overrides) {
  if (overrides === null || typeof overrides !== "object") {
    return "";
  }
  const base = name === "light" || name === "dark" || name === "cream" ? name : "system";
  const frame = declarations(overrides.colours);
  let css = "";
  if (frame !== "") {
    css += `${FRAME_SELECTORS[base]} {${frame} }\n`;
  }
  if (base === "cream") {
    const card = declarations(overrides.cardColours);
    if (card !== "") {
      css += `${CREAM_CARD_SELECTOR} {${card} }\n`;
    }
    if (frame !== "") {
      css += `${CREAM_BAR_SELECTOR} {${frame} }\n`;
    }
  }
  return css;
}

// Adds, replaces or (for "") removes this module's adopted stylesheet.
function applySheet(doc, css) {
  if (!doc || !Array.isArray(doc.adoptedStyleSheets)) {
    return;
  }
  const others = doc.adoptedStyleSheets.filter((sheet) => sheet !== customSheet);
  if (css === "") {
    if (others.length !== doc.adoptedStyleSheets.length) {
      doc.adoptedStyleSheets = others;
    }
    return;
  }
  if (typeof globalThis.CSSStyleSheet !== "function") {
    return;
  }
  if (customSheet === null || others.length === doc.adoptedStyleSheets.length) {
    customSheet = new globalThis.CSSStyleSheet();
  }
  customSheet.replaceSync(css);
  doc.adoptedStyleSheets = [...others, customSheet];
}

/**
 * Sets or removes data-theme on the document's root element; only "light", "dark" and "cream" are kept. Then applies
 * the overrides of a custom theme as an adopted stylesheet, or removes it when there are none. Last, it dispatches the
 * "context-theme" event on document (detail { name }) when the host can.
 */
export function setTheme(name, overrides) {
  const doc = globalThis.document;
  const root = doc && doc.documentElement;
  if (!root) {
    return;
  }
  if (name === "light" || name === "dark" || name === "cream") {
    root.setAttribute("data-theme", name);
  } else {
    root.removeAttribute("data-theme");
  }
  applySheet(doc, themeCss(name, overrides));
  dispatchTheme(doc, name);
}

// Tells listeners (the title bar script) that the theme was applied; skipped where the host has no events.
function dispatchTheme(doc, name) {
  if (typeof doc.dispatchEvent !== "function" || typeof globalThis.CustomEvent !== "function") {
    return;
  }
  doc.dispatchEvent(new globalThis.CustomEvent("context-theme", { detail: { name } }));
}

/**
 * The Mermaid theme for a render: "dark" when data-theme is "dark", or when there is none and the system prefers
 * dark; otherwise "default" (so "cream", whose diagrams sit on its light cards, too). Pure, so the tests can call it
 * for every combination.
 */
export function mermaidTheme(dataTheme, prefersDark) {
  if (dataTheme === "dark") {
    return "dark";
  }
  if (dataTheme === null || dataTheme === undefined || dataTheme === "") {
    return prefersDark === true ? "dark" : "default";
  }
  return "default";
}

/** The Mermaid theme for the page as it is now. */
export function currentMermaidTheme() {
  const root = globalThis.document && globalThis.document.documentElement;
  const dataTheme = root ? root.getAttribute("data-theme") : null;
  const prefersDark = typeof globalThis.matchMedia === "function"
    && globalThis.matchMedia("(prefers-color-scheme: dark)").matches;
  return mermaidTheme(dataTheme, prefersDark);
}
