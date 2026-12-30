// The document schema: the CommonMark nodes, task list items, link definitions (job 977), and the tag, noteLink and
// mention atoms.
// toDOM never builds <img>, <a href> or inline styles: images are a grey text placeholder and links are plain spans.
import { Schema } from "prosemirror-model";

const chips = {
  tag: { name: "tag", role: "button" },
  noteLink: { name: "note-link", role: "link" },
  mention: { name: "mention", role: "link" },
};

/**
 * The toDOM spec of a chip (kind "tag", "noteLink" or "mention"): a span with raw as its text. A click can focus it, but
 * it is no Tab stop (job 644: Tab indents); the keyboard opens it with Enter while it is node-selected.
 */
export function chipDom(kind, raw) {
  const chip = chips[kind];
  return ["span", { class: "chip " + chip.name + " accent", title: raw, tabindex: "-1", role: chip.role }, raw];
}

/**
 * Job 918 (folded in from #426): the title of a link span. It is the href as written; an http(s) href whose written
 * host (after "//", up to the first "/", "?" or "#") has a char above U+007F gets " (host: <punycode host>)" from the
 * URL parser, so a look-alike host shows its xn-- form. Without URL, or when it throws, the title is the href alone.
 */
export function linkTitle(href) {
  const text = String(href);
  const web = /^https?:\/\/([^/?#]*)/i.exec(text);
  if (!web || !/[^\u0000-\u007f]/.test(web[1]) || typeof URL !== "function") {
    return text;
  }
  try {
    return text + " (host: " + new URL(text).hostname + ")";
  } catch {
    return text;
  }
}

/**
 * The toDOM spec of a heading of that level: level 1 is drawn as h2, so the page title is the only level-1 heading,
 * with the class heading-level-1 so editor.css can draw it bigger than level 2.
 */
export function headingDom(level) {
  if (level <= 1) {
    return ["h2", { class: "heading-level-1" }, 0];
  }
  return ["h" + level, 0];
}

export const schema = new Schema({
  nodes: {
    doc: {
      content: "block+",
      // False when the file did not end with a newline, so such a file still round-trips.
      attrs: { trailingNewline: { default: true } },
    },
    paragraph: {
      content: "inline*",
      group: "block",
      parseDOM: [{ tag: "p" }],
      toDOM() { return ["p", 0]; },
    },
    blockquote: {
      content: "block+",
      group: "block",
      parseDOM: [{ tag: "blockquote" }],
      toDOM() { return ["blockquote", 0]; },
    },
    horizontal_rule: {
      group: "block",
      parseDOM: [{ tag: "hr" }],
      toDOM() { return ["div", ["hr"]]; },
    },
    heading: {
      attrs: { level: { default: 1 } },
      content: "inline*",
      group: "block",
      defining: true,
      parseDOM: [1, 2, 3, 4, 5, 6].map(level => ({ tag: "h" + level, attrs: { level } })),
      // The level itself is kept, so a "# " line is saved as "# ".
      toDOM(node) { return headingDom(node.attrs.level); },
    },
    code_block: {
      content: "text*",
      group: "block",
      code: true,
      defining: true,
      marks: "",
      // fence: the opening fence as written ("~~~" keeps a tilde fence); "" for an indented block or a typed one.
      attrs: { params: { default: "" }, fence: { default: "" } },
      parseDOM: [{ tag: "pre", preserveWhitespace: "full" }],
      toDOM() { return ["pre", ["code", 0]]; },
    },
    // Job 977: a reference link's definition ([ref]: url "title"), its source lines as plain, editable text: no marks
    // and no chips, so nothing in it is a link that can be clicked. tight: no blank line followed it in the file.
    link_definition: {
      content: "text*",
      group: "block",
      marks: "",
      attrs: { tight: { default: false } },
      toDOM() { return ["p", { class: "link-definition" }, 0]; },
    },
    ordered_list: {
      content: "list_item+",
      group: "block",
      attrs: { order: { default: 1 }, tight: { default: true } },
      parseDOM: [{ tag: "ol", getAttrs: dom => ({ order: dom.hasAttribute("start") ? +dom.getAttribute("start") || 1 : 1 }) }],
      toDOM(node) { return ["ol", { start: node.attrs.order === 1 ? null : String(node.attrs.order) }, 0]; },
    },
    bullet_list: {
      content: "list_item+",
      group: "block",
      // side (job 1110): "pro" for the list of "- + x", "con" for that of "- - x" (a list that starts a bullet), else null.
      attrs: { tight: { default: true }, side: { default: null } },
      parseDOM: [{ tag: "ul", getAttrs: dom => ({
        side: dom.classList.contains("pro") ? "pro" : dom.classList.contains("con") ? "con" : null,
      }) }],
      toDOM(node) { return ["ul", node.attrs.side === null ? {} : { class: node.attrs.side }, 0]; },
    },
    list_item: {
      // Job 584: any block may come first, so "- ## Heading" and a fenced block under a bullet parse (outline notes).
      content: "block+",
      defining: true,
      // checked null: a plain item; true / false: a task item. kind "global": a note todo (- GDONE / - GLATER / - GNOW)
      // that the todo views list; "local": a checkbox that stays in its note (- DONE / - LATER / - NOW); "carry": a
      // local checkbox carried to the next meeting (- [>], job 330, never checked); null for a plain item. now (job
      // 602): an open task in progress (NOW / GNOW).
      attrs: { checked: { default: null }, kind: { default: null }, now: { default: false } },
      parseDOM: [{ tag: "li" }],
      toDOM(node) {
        if (node.attrs.checked === null) {
          return ["li", 0];
        }
        return ["li", { class: taskClass(node) }, ["div", { class: "task-body" }, 0]];
      },
    },
    text: { group: "inline" },
    // #tag or #[tag with spaces]; raw keeps the text exactly as written.
    tag: {
      inline: true,
      group: "inline",
      atom: true,
      selectable: true,
      attrs: { raw: {}, tag: {} },
      toDOM(node) { return chipDom("tag", node.attrs.raw); },
    },
    // [[Note]] or [[Note|alias]]; raw keeps the text exactly as written, target is the trimmed inner text.
    noteLink: {
      inline: true,
      group: "inline",
      atom: true,
      selectable: true,
      attrs: { raw: {}, target: {} },
      toDOM(node) { return chipDom("noteLink", node.attrs.raw); },
    },
    // @[Person name]; raw keeps the text exactly as written, name is the normalized person name.
    mention: {
      inline: true,
      group: "inline",
      atom: true,
      selectable: true,
      attrs: { raw: {}, name: {} },
      toDOM(node) { return chipDom("mention", node.attrs.raw); },
    },
    image: {
      inline: true,
      group: "inline",
      atom: true,
      attrs: { src: {}, alt: { default: null }, title: { default: null } },
      toDOM(node) {
        const alt = node.attrs.alt || "";
        return ["span", { class: "image-placeholder grey", title: node.attrs.src }, alt ? "[image: " + alt + "]" : "[image]"];
      },
    },
    hard_break: {
      inline: true,
      group: "inline",
      selectable: false,
      parseDOM: [{ tag: "br" }],
      toDOM() { return ["br"]; },
    },
  },
  marks: {
    em: {
      parseDOM: [{ tag: "i" }, { tag: "em" }],
      toDOM() { return ["em"]; },
    },
    strong: {
      parseDOM: [{ tag: "strong" }, { tag: "b" }],
      toDOM() { return ["strong"]; },
    },
    // Job 686: ~~text~~, drawn crossed out by the browser's own <s> (no attribute, no inline style).
    strikethrough: {
      parseDOM: [{ tag: "s" }, { tag: "del" }, { tag: "strike" }],
      toDOM() { return ["s"]; },
    },
    // Rendered without a live href: a span with the address in its title (job 918: plus the punycode host of a
    // non-ASCII http(s) host, linkTitle). Job 354: raw is the link's source as written ([text](dest) or <url>), dest
    // what stood between its parentheses, sig and inner what its text looked like when parsed or typed; the serializer
    // writes raw back while the text is unchanged (markdown.js). Job 977: ref is the label a reference link refers to
    // as written ([a][ref], [a][] or [a]), so a renamed one is written [text][ref].
    link: {
      attrs: { href: {}, title: { default: null }, raw: { default: null }, dest: { default: null }, ref: { default: null }, sig: { default: null }, inner: { default: null } },
      inclusive: false,
      toDOM(mark) { return ["span", { class: "link", title: linkTitle(mark.attrs.href) }, 0]; },
    },
    code: {
      code: true,
      parseDOM: [{ tag: "code" }],
      toDOM() { return ["code"]; },
    },
  },
});

/**
 * The class of a task item's li: "task global" or "task local" (a carried item "task local carry": it stays local),
 * plus " done" when checked and " now" when in progress (job 602).
 */
export function taskClass(node) {
  const kind = node.attrs.kind === "global" ? "global" : "local";
  return "task " + kind + (node.attrs.checked ? " done" : "") + (node.attrs.now && !node.attrs.checked ? " now" : "")
    + (node.attrs.kind === "carry" ? " carry" : "");
}
