# 553 Cream theme in the style of the Woday app

As someone who likes the look of the Woday Mac app (woday.app), I want a theme for Context in that style, so the app feels as calm and polished as Woday.

Category: ui

## What

Add a fourth choice, Cream, to the theme setting in Settings (next to System, Light and Dark; stored as "cream" in settings.json under appearance.theme). Cream mixes a dark frame with light content, as Woday does:
- Window frame, sidebar and command bar: near black (about #0d0d0f, raised parts about #1e1e20), light grey text (about #e5e5e7), the selected sidebar row a slightly lighter rounded block (about #2a2a2c).
- Content panels: warm off-white cards (about #fefdfb) that float on the dark frame with a small gap and large rounded corners (about 14-16px), dark text (about #111).
- Accent: a warm red-orange (about #e5483a) for today, the selected day, overdue times and the main button; muted text a warm grey (about #8a8a8e).
- Buttons and chips: pill shaped (fully rounded), light grey fill on the cards (about #f0efec); tags as soft tinted pills (blue, green, purple, amber).
- Headings: bold and tight (weight 700, slightly negative letter spacing), like Woday's large Today title.
Only the CSS theme variables in wwwroot/app.css and editor.css (the code colours) change, plus whatever rounding and spacing the cards need. System, Light and Dark stay as they are.

## Why

The user likes Woday's look (dark frame, cream cards, red-orange accent, pill buttons) and wants Context to offer it. A separate theme keeps today's Light and Dark unchanged for anyone who prefers them.

## Notes

Reference: the app screenshots on https://woday.app (for example https://framerusercontent.com/images/1ehn5X8dKtbPfjrvYt7rqPMik.webp). The colours above were read by eye from those screenshots; match the feel, not exact pixels. Use no Woday name, logo or artwork in the app: the theme is called Cream. Text and focus rings keep at least 4.5:1 contrast on both the dark frame and the cream cards. The theme setting comes from job 341 (SettingsStore.AppTheme, DesktopActions.SetTheme).
