# App icon

`context-icon.svg` is the source artwork (job 663, story #662; the book of job 655, story #646, reworked; job 670,
story #676, dropped the tile; job 687 redrew it from the user's Gemini picture, kept as `book-icon-reference.png`): a
simple closed book on a transparent background, turned 10° counter-clockwise (`rotate(-10 512 512)` on its one group,
so the top edge rises to the right): a `#222222` cover with a rounded spine strip at its left edge, a white page block
on the right with two black page lines, and a magenta (`#e6007e`) bookmark ribbon with a V notch hanging from the
cover's top edge. Its eight `path`s, in order: the book's silhouette (cover and page block as one outline) as a
72-wide white stroke and fill (a thin white ring, 14 units outside the black edge, that keeps the book visible on dark
Docks and taskbars), the same silhouette as a 44-wide black (`#111111`) stroke and fill (the black edge), the white page
block, the cover and the spine (`#222222` with a 16-wide `#111111` stroke), the two page lines (in a `g` that strokes
them `#111111`) and the bookmark, on a line of its own so `make-icons.sh` can swap or drop it. The book with its ring
is about 885 tall in the 1024 box and centred. It uses only plain shapes (no `rect`, gradient, `<defs>`, text, image,
style or `class` attributes); the only colours are `#ffffff`, `#111111`, `#222222` and `#e6007e`.
The five icon files are made from it and committed:

- `Context.icns`: the macOS bundle icon (`.github/scripts/macos-app.sh` copies it to `Context.app/Contents/Resources/`).
- `Context.ico`: the Windows exe icon (`ApplicationIcon`), the window icon on Windows and the `Setup.exe` icon (`vpk pack --icon`).
  Sizes 16, 24, 32, 48, 64 and 256, stored as PNG entries.
- `Context.png`: 512x512, the window icon off Windows.
- `Context-base.png` and `Context-bookmark.png` (job 663): the running app's icon in two layers, 512x512 each. The
  base is the icon without the bookmark; the bookmark layer holds only the bookmark's coverage in its alpha. The app
  paints the theme's accent through the bookmark over the base (the Dock icon on macOS, the window icon elsewhere), so
  the bookmark follows the theme; the fuchsia accent gives `Context.png` back within 8 per channel (the tests allow at
  most three pixels where sips' scaling overshoots past the bookmark's pink, within 16; the job 687 render has
  none). Both layers are transparent wherever the icon is.

`book-icon-reference.png` (job 687) is the user's Gemini picture the book was redrawn from, scaled to 512 px
(`sips -Z 512`) and kept for the record. It is not content, not in the build output, and nothing reads it.

`sidebar-pattern-light.jpg` and `sidebar-pattern-dark.jpg` (job 707, story #694) are the user's references for the
faint book pattern behind the left sidebar (`SidebarPattern.razor`), scaled to 512 px (`sips -Z 512`) and kept for the
record. The pattern is drawn as an inline SVG tile and follows the app icon's ribbon (from the cover's top edge), not
the references' ribbon below the book. Like `book-icon-reference.png`, they are not content, not in the build output,
and nothing reads them.

`context-icon-dark.svg` is the dark variant. Since job 670 it is the same as the light file: without a tile, the book
with its white ring works on light and dark backgrounds alike. Nothing picks the app icon by theme yet, so no icon file
is made from it and it doesn't ship (like the light SVG, it stays out of the build output).

After changing the light SVG, run `sh src/Context.Desktop/Assets/make-icons.sh` on a Mac and commit the five files.
It uses only tools that come with macOS (`sips` renders the SVG and scales it, `iconutil` packs the `.icns`,
`python3` writes the `.ico` and the two layers). The layers come from three renders, each made like `Context.png`:
the SVG with a black bookmark, with a white one and without it. Where the black and white renders match, the bookmark
doesn't reach the pixel; elsewhere their difference is a first guess at the bookmark's alpha, and the script then picks,
per pixel, the alpha and pink-free base whose fuchsia compose comes closest to `Context.png`. `dotnet build` and `dotnet test` never run it.
