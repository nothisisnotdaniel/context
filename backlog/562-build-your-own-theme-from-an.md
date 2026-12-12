# 562 Build your own theme from an existing one

As someone who wants Context to look a little different from the built-in themes, I want to make my own theme from one of them, so I can tune the colours without waiting for a new built-in theme.

Category: feature

## What

- In Settings → Appearance, a 'New theme…' action starts a theme from an existing one (System, Light, Dark, Cream or another custom theme) and asks for a name.
- The editor shows the theme's main colours as named colour pickers (at least background, panel/card, frame, text, muted text, line, accent, text on accent, selected row, tag fill and tag text); the window shows each change live, and Save or Cancel ends it.
- A saved theme is one small file per theme in a themes folder of the data folder (for example themes/<slug>.json): its name, the theme it is based on, and only the colours that differ from it. Unknown keys and invalid colour values are ignored, so a hand-edited or shared file can never break the window.
- Every theme file in that folder appears as a choice in the theme setting next to System, Light, Dark and Cream, and is picked up again when the file changes (as other data-folder files are). Custom themes can be edited, renamed and deleted (with a confirm) in Settings.
- The chosen custom theme is stored in settings.json under appearance.theme as custom:<slug>; a missing or unreadable file falls back to its base theme, then to System.

## Why

The built-in themes are a fixed set, and small taste changes (a dimmer card, a different accent) each needed a new factory job. A theme file plus an editor lets the user tune colours themselves and share a theme as a file, and gives the factory a cheap way to ship new presets.

## Notes

- Themes are CSS variables on :root[data-theme=...] in wwwroot/app.css (Cream's frame and card blocks set different values: the editor needs both sets for a theme based on Cream). Code colours (--code-*) may stay with the base theme in this first version.
- Keep the contrast rule of #553: show a warning in the editor when text or focus rings drop below 4.5:1 against their background, but let the user save.
- The theme setting comes from job 341 (SettingsStore.AppTheme, DesktopActions.SetTheme); Cream from job 575.
