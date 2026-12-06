# 228 Tags and links panel fixes

As a Context user, I want the tags and links panels to be clear and accessible, so that I can find and follow my notes easily.

Category: bug

## What

- Desktop tags and links: call counter for load tests (was #134): Add a test-visible call counter (or a test seam) on DesktopState so tests for AC-7 (no queries for Sensitive notes) and AC-8 (stale results dropped) assert on query calls instead of side effects.
- Desktop panels: skip StateHasChanged after disposal (was #135): Guard the post-load StateHasChanged in TagsPanel.razor and LinksPanel.razor (or StateComponent) with a disposed flag or cancellation token.
- Links panel: no 'has no linked notes' flash during rename (was #136): While a rename is in progress, keep the previous rows or a neutral loading line in LinksPanel.razor instead of '<old name> has no linked notes.'; adjust AC-6 wording for NoSuchNote if needed.
- Tags and links panels: announce loaded rows (was #137): Add a live announcement (e.g. a polite status line with the row count) when TagsPanel or LinksPanel finishes loading.

## Why

- #134: Review-code (job 137) found AC-7 and AC-8 are proven only indirectly; a regression could slip past the current tests.
- #135: Review-code (job 137): a panel disposed mid-load still calls StateHasChanged; Blazor tolerates it, but it is untidy and could hide real disposal bugs.
- #136: Review-ux (job 137): the brief wrong message is cosmetic but confusing.
- #137: Review-ux (job 137): the status lines are role=status, but row changes have no live announcement.

## Notes

- Merges #134, #135, #136, #137 on 2026-11-16, to save the fixed cost of one job per item.
- Cheap mode is enough: panel text, labels and small layout fixes.
- #134: Proposed by job 137-desktop-tags-links (`factory/jobs/137-desktop-tags-links/`).
- #135: Proposed by job 137-desktop-tags-links (`factory/jobs/137-desktop-tags-links/`).
- #136: Proposed by job 137-desktop-tags-links (`factory/jobs/137-desktop-tags-links/`).
- #137: Proposed by job 137-desktop-tags-links (`factory/jobs/137-desktop-tags-links/`).

## Long selected-tag heading from #138

Keep the selected tag's result heading readable within the main pane and separate from the Board and Close buttons. Wrap a single valid 50-character tag or truncate it with access to its full name. Avoid horizontal scrolling of the whole pane for this heading and keep both actions usable. On Windows develop `29b1b32c`, the 691.36 px tag extended 151.36 px outside the pane at a 1084 px client and 415.36 px at 820 px. The two controls covered 110 px of its text in both Light and Dark. Repeat #138 at both widths using a short and a long tag.

Backlog grooming 2026-12-06: #138 was merged into this item. Its story follows; do both.

### 138 Look at the tags and links panels in a running window

As the owner, I want the new tags view and links panel checked by eye in light and dark mode, so that layout problems tests cannot see are caught.

Category: ui

## What

Run the desktop app and check the 30vh tag list, long-name truncation, pressed state and both themes; note any problems as backlog items.

## Why

Review-ui and review-ux (job 137): the CSS was never viewed in a running window.

## Notes

Proposed by job 137-desktop-tags-links (`factory/jobs/137-desktop-tags-links/`).

## Windows verification, 2026-11-24

On develop `29b1b32c`, Light and Dark passed the list and link checks at 1084 × 711 and 820 × 560 CSS px. With 80 tags the scrolling list measured 213.30 and 168 px (30 vh). Long tag and note buttons displayed ellipses, retained full titles and opened the correct results or note. The pressed fill was visible in both themes and moved exclusively to the selected tag. The links panel showed 29 relationships.

The selected tag's result heading overflows. With one valid 50-character tag the text extended 151.36 px beyond the main pane at normal size and 415.36 px at 820 px wide. Board and Close covered 110 px of the tag in both sizes and themes. A short tag had no overlap. Repeat after [#228](228-tags-and-links-panel-fixes.md).
