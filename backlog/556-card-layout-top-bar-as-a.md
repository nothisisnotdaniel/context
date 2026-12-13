# 556 Card layout: top bar as a frame row with a pill search field

As someone who likes Woday's calm layout, I want Context's top bar to sit on the frame above the cards, with round buttons and a centred pill search field, so the window looks as tidy as Woday's.

Category: ui

## What

Turn the top bar into a frame row above the cards (every theme). Back/forward, sidebar toggle and new become round icon buttons. Put a pill-shaped search field in the middle, with its shortcut hint at the right; it opens whatever the bar opens today (command palette or find). Keep every existing button, shortcut and behaviour.

## Why

Part (a) of #554's layout, split off because it changes markup. Job 577 did only the CSS part.

## Notes

From job 577's spec, Out of scope (a). Layout in src/Context.Desktop/Main.razor and wwwroot/app.css. Keep 4.5:1 contrast and visible focus rings. Use no Woday name, logo or artwork.
