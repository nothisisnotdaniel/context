# On this day

Job 1005. At start the desktop can show a banner of notes whose name holds a date that is "on this day": the same day
1, 3 and 6 months ago, or the same day in any earlier year. It is read-only: nothing is written to notes, and the only
new state is the banner setting and the date it last showed, both in `settings.json`.

## Matching (Core)

`src/Context.Core/OnThisDay.cs`, a pure Core class; the desktop only shows its result.

- `OnThisDay.NameDate(name)` reads the first real `yyyy-MM-dd` token with no digit right before or after it, anywhere in
  the full note name (`2025-12-25`, `2025-12-25 Standup`, `Meetings/Standup/2025-12-25`, `Trip 2025-12-25 notes`). An
  invalid token (`2025-02-30`) is skipped, so `2025-02-30 x 2024-01-01` gives 2024-01-01; `12025-12-25`,
  `2025-12-251` and a name with no date give null.
- `OnThisDay.Ago(date, today)` gives `OnThisDayAgo(Months, 1|3|6)` or `OnThisDayAgo(Years, k)`, or null. A date of
  today or later never matches. The month offsets come first, then the years. A date matches an offset when it is
  `today.AddMonths(-n)` (or `AddYears(-k)`), so the 31st falls back to the 30th or 28th and 29 February to 28
  February. When today is the last day of its month, the days a shorter month cuts off match too: on 2026-04-30 both
  2026-03-30 and 2026-03-31 are 1 month ago, and on 2027-02-28 the note of 2024-02-29 is 3 years ago.
- `OnThisDay.Find(store, today)` lists the notes and returns `OnThisDayView(Notes, Unreadable)`: every match as
  `OnThisDayNote(Name, Date, Ago)`, newest date first, ties by name (ordinal). A folder that can't be listed gives
  `Unreadable` and no notes. Sensitive notes (`.ctxs`) are never listed, and notes tagged `#private`, the subpages of
  a `#private` note and notes that can't be read are left out (`PrivateText.TaggedInStore`, read only for the notes
  whose name matches). A second overload takes the listing `DesktopState.Build` already has.

## Setting

`settings.json` keeps `"onThisDay":{"banner":"off|daily|always","lastShown":"yyyy-MM-dd"}`
(`SettingsStore.ReadOnThisDay`, `SaveOnThisDayBanner`, `MarkOnThisDayShown`; each write keeps the other value of the
section and every other property). A missing or unknown `banner` is `daily`; a missing or invalid `lastShown` is
never shown. The Settings page has an **On this day** section between Teams calls and Meeting notes: three `aria-pressed`
buttons, `Off`, `Once a day` and `Every start`, and a grey hint. A click saves through
`DesktopActions.SaveOnThisDayBanner` and the status bar says `On this day banner: <choice>.`; a broken file is not
changed and shows the red `Can't read settings.json. Nothing was saved.`.

## At start

`Program.cs` calls `DesktopActions.AutoOnThisDay()` once, after `AutoOpenToday()` and before the first `AutoWrites`.
With matches it offers the banner through `DesktopState.OfferOnThisDay()`, and `Main` takes the offer
(`DesktopState.TakeOnThisDay()`) and shows it:

- `daily` and no `lastShown` of today: it writes `lastShown` = today and offers; when that write fails it still offers.
  A second start that day offers nothing.
- `always`: it offers at every start and writes nothing.
- `off`, no matches or a `settings.json` that can't be read: it offers and writes nothing.

It never writes a note and never throws.

## Banner, button and page (desktop)

- `OnThisDayBanner.razor` sits first in `main.current-region`: `section.on-this-day` (`aria-label` `On this day`), an
  `h3`, the icon-only `button.on-this-day-close` and one `button.on-this-day-row` per note (at most 5, the newest):
  `span.name` (through `DesktopText.OneLine`, the full name in `title`) and a grey `span.ago` (`1 month ago`,
  `3 months ago`, `6 months ago`, `1 year ago`, `<k> years ago`). Over 5 notes a grey link-styled
  `button.on-this-day-more` reads `and <N> more`. A row opens its note through Main's normal open flow (the discard
  dialog for a dirty note) and closes the banner; Close closes it.
- `button.on-this-day-open` in the top bar, right after the Journal button, shows only when the snapshot has matches
  (`DesktopSnapshot.OnThisDay`, built on every refresh) and shows the banner, also with the setting `off`.
- `and N more` closes the banner and opens the On this day page (`OnThisDayPanel.razor`) in place of the note area:
  `section.page.on-this-day-panel` with a `.panel-bar` (`h2`, icon-only Close) and every match in
  `ul.on-this-day-all`, rows built like the banner's. A row opens its note through `Main.RequestOpen`; Close returns to
  no page, and another page, Today or a note opening closes it as other pages do. Before the first snapshot it shows
  grey `Loading…`, for an unreadable folder red `Can't read the notes.`, and with no matches grey
  `No notes from this day.`.

The banner, the page, their rows, Close and the button write nothing and name no `Actions.`. The styles in
`wwwroot/app.css` use theme variables only.

## Tests

`OnThisDayTests` (Core: `Ago`, `NameDate`, `Find` over real temp files with a `FileSnapshot` before and after),
`SettingsStoreTests` (the `onThisDay` section), `OnThisDayActionsTests` (`AutoOnThisDay` per setting, the failed write,
`SaveOnThisDayBanner`), `OnThisDayBannerTests` and `OnThisDayPanelTests` (bUnit, alone and through `Main`),
`TopBarTests`, `SettingsPanelTests`, `DesktopSnapshotTests` and `DesktopSourceTests` (the start-up call list and the
write rules).
