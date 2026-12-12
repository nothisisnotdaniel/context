# 554 Card layout in the style of the Woday app

As someone who likes how the Woday Mac app (woday.app) is laid out, I want Context's window to use the same calm card layout, so it feels as tidy and polished as Woday in every theme.

Category: ui

## What

Change Context's layout, in every theme (System, Light, Dark and Cream), to follow Woday's. Only colours stay theme specific; shapes, spacing and structure below are shared:
- Frame and cards: the window background is the frame. The middle area (current-region) and the right todo sidebar (todos-region) each become a floating card with large rounded corners (about 14-16px), a small gap between them and around them, and the frame showing through the gaps. The left notes sidebar (notes-region) stays flat on the frame, without a card.
- Top bar: round icon buttons (sidebar toggle, new, back/forward) and a pill-shaped search field in the middle with its shortcut hint at the right (opening the existing command palette or find, whichever the bar opens today).
- Left sidebar: icon plus label rows; the selected row is a rounded block; section headings (for example favourites, folders, tags) are small grey labels that fold their section open and closed.
- Page header: a large bold title (weight 700, slightly negative letter spacing), the date or subtitle in small grey text under it, and the page's actions as pill buttons at the top right of the card.
- Lists: todo rows get round checkboxes, a second small grey line with date and time (time in the accent colour when overdue), and tags as small tinted pills; group headings are small grey labels.
- Buttons and chips everywhere: pill shaped.
Keep every existing feature, shortcut, resizer and collapse state; this changes how things look and where they sit, not what they do.

## Why

The user likes Woday's overall look, not only its colours (#553), and wants Context's layout to match in every theme.

## Notes

Reference: the app screenshots on https://woday.app (for example https://framerusercontent.com/images/1ehn5X8dKtbPfjrvYt7rqPMik.webp): dark frame, flat left sidebar, two floating cream cards (Today and Inbox), round toolbar buttons, centred pill search field. Match the feel, not exact pixels. Use no Woday name, logo or artwork. Layout lives in src/Context.Desktop/Main.razor (notes-region, current-region, todos-region, sidebar-head, sidebar-resizer) and wwwroot/app.css. Keep 4.5:1 text contrast and visible focus rings in every theme. Large enough to split into several jobs if the spec writer finds it too big.
