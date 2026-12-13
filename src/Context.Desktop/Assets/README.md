# App icon

`context-icon.svg` is the source artwork (job 663, story #662; the folded book of job 655, story #646, redrawn): a
black book (`#111111`) whose slanted folded top shows a white page behind the front cover, a magenta (`#e6007e`)
bookmark hanging from the top of the cover, and around both a white gap and a black edge, on a white rounded square
(`#ffffff`, thin `#d9d9de` outline). Every part is a filled shape, none a stroke: `edge` (black) and `gap` (white) are
the whole book grown by 48 and 22 on every side, then `back` (folded top and front cover in one black shape) and
`page`, which ends 48 above the cover; then `cover-edge` (black) and `cover-gap` (white), the front cover's outline
at the same 48 and 22. Both run along the cover's top and curve round its rounded top-left corner; the black band ends
there on the book's black, and the white gap runs on down the cover's left side into the book's bottom white gap, so it
parts the cover from the spine (the black strip at the book's left, which ends in a half circle where the book's
bottom-left corner starts). All four cover corners are rounded (56); on the right both bands reach the book's own
bands. Then `bookmark`. Each layer is drawn over the one before, so
the bands meet with no seam. It uses only plain shapes (one `rect` and seven
`path`s with whole numbers): no group, transform, gradient, `<defs>`, text or `class` attributes.
The three icon files are made from it and committed:

- `Context.icns`: the macOS bundle icon (`.github/scripts/macos-app.sh` copies it to `Context.app/Contents/Resources/`).
- `Context.ico`: the Windows exe icon (`ApplicationIcon`), the window icon on Windows and the `Setup.exe` icon (`vpk pack --icon`).
  Sizes 16, 24, 32, 48, 64 and 256, stored as PNG entries.
- `Context.png`: 512x512, the window icon off Windows.

`context-icon-dark.svg` is the dark variant: white filled shapes (`outline`, the whole book grown by 26 on every side,
and `cover-outline`, the front cover's top outline at 26, running down the cover's left side like the light `cover-gap`) with the
same `back`, `page` and `bookmark`, on a dark
rounded square (`#1c1c1e`, thin `#2c2c2e` outline).
Nothing picks the app icon by theme yet, so no icon file is made from it and it doesn't ship (like the light SVG, it
stays out of the build output).

After changing the light SVG, run `sh src/Context.Desktop/Assets/make-icons.sh` on a Mac and commit the three files.
It uses only tools that come with macOS (`sips` renders the SVG and scales it, `iconutil` packs the `.icns`,
`python3` writes the `.ico`). `dotnet build` and `dotnet test` never run it.
