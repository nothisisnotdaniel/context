# App icon

`context-icon.svg` is the source artwork (job 663, story #662; the book of job 655, story #646, reworked; job 670,
story #676, dropped the tile): a closed black book (`#111111`) whose back cover rises behind the front cover with a
slanted top, a white page block with three black page lines between the two covers' tops, and a magenta (`#e6007e`)
bookmark hanging from the top of the front cover, on a transparent background. The book's outline is the same body
path drawn four times: an 88-wide white stroke and fill (a thin white ring, 12 units outside the black edge, that keeps
the book visible on dark Docks and taskbars), a 64-wide black stroke (the black edge), a 32-wide white stroke (the white
gap) and the black fill. The book group is `translate(-126.5 -130.5) scale(1.25)`, so the book with its ring is about
896 tall and centred in the 1024 box (the space the old white tile took). It uses only plain shapes (nine `path`s, a
`g` with that transform and round joins and caps, and a `g` that strokes the page lines; no `rect`): no gradient, no
`<defs>`, no text, no `class` attributes.
The five icon files are made from it and committed:

- `Context.icns`: the macOS bundle icon (`.github/scripts/macos-app.sh` copies it to `Context.app/Contents/Resources/`).
- `Context.ico`: the Windows exe icon (`ApplicationIcon`), the window icon on Windows and the `Setup.exe` icon (`vpk pack --icon`).
  Sizes 16, 24, 32, 48, 64 and 256, stored as PNG entries.
- `Context.png`: 512x512, the window icon off Windows.
- `Context-base.png` and `Context-bookmark.png` (job 663): the running app's icon in two layers, 512x512 each. The
  base is the icon without the bookmark; the bookmark layer holds only the bookmark's coverage in its alpha. The app
  paints the theme's accent through the bookmark over the base (the Dock icon on macOS, the window icon elsewhere), so
  the bookmark follows the theme; the fuchsia accent gives `Context.png` back within 8 per channel (except the one pixel
  (208,320) at the bookmark's lower left point, where sips' scaling overshot past the bookmark's pink; within 16). Both
  layers are transparent wherever the icon is.

`context-icon-dark.svg` is the dark variant. Since job 670 it is the same as the light file: without a tile, the book
with its white ring works on light and dark backgrounds alike. Nothing picks the app icon by theme yet, so no icon file
is made from it and it doesn't ship (like the light SVG, it stays out of the build output).

After changing the light SVG, run `sh src/Context.Desktop/Assets/make-icons.sh` on a Mac and commit the five files.
It uses only tools that come with macOS (`sips` renders the SVG and scales it, `iconutil` packs the `.icns`,
`python3` writes the `.ico` and the two layers). The layers come from three renders, each made like `Context.png`:
the SVG with a black bookmark, with a white one and without it. Where the black and white renders match, the bookmark
doesn't reach the pixel; elsewhere their difference is a first guess at the bookmark's alpha, and the script then picks,
per pixel, the alpha and pink-free base whose fuchsia compose comes closest to `Context.png`. `dotnet build` and `dotnet test` never run it.
