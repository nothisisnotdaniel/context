// The bundle's entry: everything the page and the tests use hangs off globalThis.ContextEditor.
import { roundTrip, isLossless, renamedLinkMarkdown, inlineNodes, docJson, lowerInvariant, webHref, mailHref, splitTitle, outline, attributeRows, editAttributes, attributeSplit, isOutlineBody, oldEscapeCleanupJson, escapesReadDocJson, MaxEscapeChecks } from "./markdown.js";
import { chipDom, headingDom } from "./schema.js";
import { opensChip, typedBlock, typedMarkdown, commandMarkdown, keySequenceMarkdown, typedAtMarkdown, typedAtJson, clickedLinkJson, linkDomJson, toggledMarkdown, carriedMarkdown, cycledMarkdown, taskClassesJson, changedCodeBlocksJson, changedCodeBlocksSpliceJson, copyText, copyToClipboard, toggleInlineCodeIn, toggleCodeBlockIn, mount, getMarkdown, isDirty, markClean, markCleanIf, destroy, focus, insertAttachment, headings, scrollToHeading, scrollToLine, lineBlockText, attributes, setAttributes, setLinkTitle, applyDecisionEdits, decisionReferencesIn, setDecisionTitles, setDecisionPrefixes, scrollToDecision, decisionEditsMarkdown, decisionRefsJson, optionPointsJson, setGlossary, glossaryDecorationsJson, glossaryMetaJson, setWorkItemHover, setWorkItemTip, workItemDecorationsJson, workItemMetaJson, isDrawingSrc, imageViewTest, imageKeyJson, removedImageJson, removeImage, appendSummary, appendedSummaryJson, addTodoLine, addedTodoLinesJson, setRewrite, rewriteSelection, replaceSelection, rewrittenJson, rewritePopupTest, EditorBarMargin, outlineKeySequenceMarkdown, outlinePastedMarkdown, openedJson, collapseJson, listItemViewTest, todoMoveJson, applyTodoMoves, chipKeyJson, clickedChipJson, escapeStoppedJson, inlineCodeCopiesJson, inlineCodeTabJson, selectedText, selectedTextFor, tablePreviewJson, tableKeyJson, tableWidgetTest, habitsJson, habitsWidgetTest, setHabits, noteLinkTargetsJson, noteLinkPickJson } from "./view.js";
import { tableRows } from "./table.js";
import { moveQuery, moveRows, moveKey, moveAttrs, applyTodoMovesText } from "./todomove.js";
import { glossaryMatches } from "./glossary.js";
import { decisionsJson, decisionReferences, applyDecisionEditsText, withFolderLine, pickerQuery, pickerRows, pickerKey, pickerAttrs, copyButtonAttrs } from "./decisions.js";
import { pastedMarkdown, pastedDocJson, titledMarkdown, pastedImagesJson, pastedTypedMarkdown, titledCaret } from "./paste.js";
import { isMermaidFence, mermaidResultJson, shouldRender, svgDataUrl, mermaidViewTest, redrawDiagrams } from "./mermaid.js";
import { tokensJson, languageOptionsJson, withLanguage } from "./highlight.js";
import { setTheme, themeCss, mermaidTheme } from "./theme.js";
import { setSidebars, setSplit, splitBox, watchWidth } from "./sidebars.js";
import { regionScrollTop, setRegionScrollTop, focusLost, pickerLeft } from "./region.js";

// A file dropped anywhere in the window must never navigate the web view: the editor handles its own drops.
if (typeof globalThis.addEventListener === "function") {
  const block = event => {
    event.preventDefault();
  };
  globalThis.addEventListener("dragover", block);
  globalThis.addEventListener("drop", block);
  // A right click shows no browser menu (Back, Reload, Inspect) on the app's own surface; text inputs and the note
  // editor keep the platform's text menu (Cut, Copy, Paste).
  // Ctrl/Cmd+P opens the quick switcher (job 364) and must never reach the web view's print command.
  globalThis.addEventListener("keydown", event => {
    if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && typeof event.key === "string"
      && event.key.toLowerCase() === "p") {
      event.preventDefault();
    }
  });
  globalThis.addEventListener("contextmenu", event => {
    const target = event.target;
    if (target && typeof target.closest === "function") {
      // Job 801: an input or text area, or editable editor text, keeps the native menu; a non-editable node
      // inside the editor (a tag or note-link chip) does not.
      if (target.closest("input, textarea") !== null) {
        return;
      }
      if (target.closest('[contenteditable="false"]') === null && target.closest('[contenteditable="true"]') !== null) {
        return;
      }
    }
    event.preventDefault();
  });
}

globalThis.ContextEditor = Object.freeze({
  // Job 489: the editor's top scroll margin, the sticky bar's height plus 5.
  EditorBarMargin,
  // DOM-free: run in the tests too.
  roundTrip,
  isLossless,
  // Job 977: renames the first link's text (test hook).
  renamedLinkMarkdown,
  inlineNodes,
  docJson,
  // Job 970: the old escape cleanup (the page calls it with the open note's text) and its test hook, the
  // escape-reading parse as JSON.
  oldEscapeCleanupJson,
  oldEscapeCleanupMax: MaxEscapeChecks,
  escapesReadDocJson,
  // Job 943: C#'s ToLowerInvariant per code point, used for tags, links and mentions.
  lowerInvariant,
  splitTitle,
  outline,
  attributeRows,
  editAttributes,
  // Job 584 (outline notes): whether a note's text opens in outline mode, and test hooks for the outline keys, the
  // multi-line paste and what mount opens.
  isOutlineBody,
  outlineKeySequenceMarkdown,
  outlinePastedMarkdown,
  openedJson,
  // Job 587 (collapsed bullets): the collapse keys, toggle and reports over a document, and the list item view (its
  // toggle) over a fake document.
  collapseJson,
  listItemViewTest,
  // Test hook: { attrs, body } of a body (the text after splitTitle's head), as JSON.
  attributeSplitJson: body => JSON.stringify(attributeSplit(body)),
  typedBlock,
  typedMarkdown,
  chipDom,
  headingDom,
  opensChip,
  pastedMarkdown,
  titledMarkdown,
  pastedTypedMarkdown,
  titledCaret,
  // Pasted pictures (job 435): which clipboard files go to OnPasteImages.
  pastedImagesJson,
  // Web links (job 354): the one web-link rule, the paste and click hooks and the link's toDOM spec.
  webHref,
  mailHref,
  pastedDocJson,
  clickedLinkJson,
  linkDomJson,
  // Mermaid diagrams (job 263): the fence test, the frame reply check (over JSON text) and the size rule.
  isMermaidFence,
  mermaidResultJson,
  shouldRender,
  // Job 912: the diagram's data: URL, and the Mermaid node view over a fake document. mermaidViewTest is a test hook
  // only: it adds nothing an in-page script could not already do (it makes detached views that post to the app's own frame).
  svgDataUrl,
  mermaidViewTest,
  // Theme (job 341): the root's data-theme, and the pure Mermaid theme rule; job 579: a custom theme's sheet. Job 912:
  // a theme change redraws the drawn diagrams with the matching Mermaid theme. Job 934: setTheme dispatches the
  // "context-theme" event on document (detail { name }) once the theme is applied, which the title bar listens for.
  setTheme: (name, overrides) => {
    setTheme(name, overrides);
    redrawDiagrams();
  },
  themeCss,
  mermaidTheme,
  // Sidebars (job 490): the two width variables on the root element, integers in bounds only.
  setSidebars,
  // Job 836: the window's width, reported to .NET once at start and on each changed resize, for the narrow view.
  watchWidth,
  // Split view (job 806): the left pane's width variable on the root element (integers in bounds only), and the split
  // note area's left edge and width for the divider drag.
  setSplit,
  splitBox,
  // Job 804: the middle column's scroll place, kept while the Decisions view is open.
  regionScrollTop,
  setRegionScrollTop,
  // Job 1144: whether the focus went with a removed element.
  focusLost,
  // Job 1076: the left of the editor's pickers, inside the middle column (DOM-free, for the tests).
  pickerLeft,
  // Code (job 283): the selection-marked command and typing hooks, the changed-block rule, syntax tokens, the language
  // picker's options and params rule, and the copy fallback chain (given its clipboard functions).
  commandMarkdown,
  keySequenceMarkdown,
  // Job 644: Enter on a node-selected chip, and a chip click.
  chipKeyJson,
  clickedChipJson,
  // Job 659: whether an Escape stops at the editor (an open completion list, the caret in a code block).
  escapeStoppedJson,
  // Job 689: the inline code Copy widgets of a document, and Tab inside an inline code span.
  inlineCodeCopiesJson,
  inlineCodeTabJson,
  // Job 681: the selected text for the search shortcut, over a ⟦ ⟧ selection.
  selectedTextFor,
  // Job 692: the table preview: the table rule, the preview over a ⟦ ⟧ selection, the arrow keys around a previewed
  // table and its widget over a fake document.
  tableRows,
  tablePreviewJson,
  tableKeyJson,
  tableWidgetTest,
  // Job 1182: the habits widget at a daily note's {{habits}} line over a ⟦ ⟧ selection, and over a fake document.
  habitsJson,
  habitsWidgetTest,
  typedAtMarkdown,
  typedAtJson,
  // Job 329: ticking a task item keeps its kind.
  toggledMarkdown,
  // Job 330: marking an open checkbox for the next meeting (- [>]) and back.
  carriedMarkdown,
  // Job 602: Mod-Enter cycles a task item LATER -> NOW -> DONE -> LATER.
  cycledMarkdown,
  taskClassesJson,
  changedCodeBlocksJson,
  changedCodeBlocksSpliceJson,
  tokensJson,
  languageOptionsJson,
  withLanguage,
  copyText,
  copyToClipboard,
  // Decisions (jobs 343, 349): the parser mirror, the save edits replayed, the folder line, the reference and Copy
  // reference decorations, and the picker's pure rules (as JSON for the tests: Jint reads plain values).
  decisionsJson,
  decisionReferences,
  applyDecisionEditsText,
  withFolderLine,
  decisionEditsMarkdown,
  decisionRefsJson,
  optionPointsJson,
  glossaryMatches,
  glossaryDecorationsJson,
  glossaryMetaJson,
  // Job 1012: the work item references (DOM-free hooks over a state of the given Markdown).
  workItemDecorationsJson,
  workItemMetaJson,
  // Drawings (job 384): the drawing source rule and the image node view over a fake editor and document.
  isDrawingSrc,
  imageViewTest,
  imageKeyJson,
  removedImageJson,
  pickerQuery,
  pickerRowsJson: (decisionsText, query) => JSON.stringify(pickerRows(JSON.parse(String(decisionsText)), query)),
  pickerKeyJson: (stateText, key) => JSON.stringify(pickerKey(JSON.parse(String(stateText)), key)),
  pickerAttrsJson: () => JSON.stringify(pickerAttrs()),
  copyButtonAttrsJson: (shownLabel, ref, open) => JSON.stringify(copyButtonAttrs(shownLabel, ref, open)),
  pickerRows,
  pickerKey,
  pickerAttrs,
  copyButtonAttrs,
  // Moving todos (job 599): the picker's pure rules (as JSON for the tests), the line removal and the picker over a
  // document.
  moveQueryJson: (text, pos) => JSON.stringify(moveQuery(text, pos)),
  moveRowsJson: (targetsText, query) => JSON.stringify(moveRows(JSON.parse(String(targetsText)), query)),
  moveKeyJson: (stateText, key) => JSON.stringify(moveKey(JSON.parse(String(stateText)), key)),
  moveAttrsJson: () => JSON.stringify(moveAttrs()),
  applyTodoMovesText,
  todoMoveJson,
  // Note links (job 957): the escaped [[..]] form the editor reads, and a pick from the [[ picker, as JSON.
  noteLinkTargetsJson,
  noteLinkPickJson,
  // Need a page.
  mount,
  getMarkdown,
  isDirty,
  markClean,
  markCleanIf,
  destroy,
  focus,
  insertAttachment,
  removeImage,
  // Job 1096: an AI summary's section at the end of the note, and its DOM-free test hook.
  appendSummary,
  appendedSummaryJson,
  // Job 1102: a suggested todo right below a line of the note's text, and its DOM-free test hook.
  addTodoLine,
  addedTodoLinesJson,
  // Job 1116: the AI rewrite: the popup on or off, the selected passage as Markdown and its replacement, and their test
  // hooks (the popup's over a fake document).
  setRewrite,
  rewriteSelection,
  replaceSelection,
  rewrittenJson,
  rewritePopupTest,
  headings,
  scrollToHeading,
  // Job 683: the jump to a line of the note's text (a last closed task), and its DOM-free test hook.
  scrollToLine,
  lineBlockText,
  attributes,
  setAttributes,
  setLinkTitle,
  selectedText,
  applyDecisionEdits,
  applyTodoMoves,
  decisionReferencesIn,
  setDecisionTitles,
  setGlossary,
  // Job 1182: the habits a daily note's widget draws.
  setHabits,
  // Job 1012: the work item hover on or off, and one item's Azure DevOps tip.
  setWorkItemHover,
  setWorkItemTip,
  setDecisionPrefixes,
  scrollToDecision,
  toggleInlineCode: toggleInlineCodeIn,
  toggleCodeBlock: toggleCodeBlockIn,
});
