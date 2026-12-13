# App icon

`context-icon.svg` is the source artwork (job 663, story #662; the folded book of job 655, story #646, redrawn): a
black book (`#111111`) whose slanted folded top shows a white page above the cover, a magenta (`#e6007e`) bookmark
hanging from the top of the cover, then a white gap and a black edge around the whole book, on a white rounded square
(`#ffffff`, thin `#d9d9de` outline). Every part is a filled shape, none a stroke: `edge` (black) and `gap` (white) are
the book's outline grown by 48 and 22 on every side, then `book` (cover and folded top in one shape, with one straight
left side), `page` and `bookmark`. Each layer is drawn over the one before, so the bands meet with no seam. It uses
only plain shapes (one `rect` and five `path`s with whole numbers): no group, transform, gradient, `<defs>`, text or
`class` attributes.
The three icon files are made from it and committed:

- `Context.icns`: the macOS bundle icon (`.github/scripts/macos-app.sh` copies it to `Context.app/Contents/Resources/`).
- `Context.ico`: the Windows exe icon (`ApplicationIcon`), the window icon on Windows and the `Setup.exe` icon (`vpk pack --icon`).
  Sizes 16, 24, 32, 48, 64 and 256, stored as PNG entries.
- `Context.png`: 512x512, the window icon off Windows.

`context-icon-dark.svg` is the dark variant: a white filled shape (`outline`, the book grown by 26 on every side)
behind the same `book`, `page` and `bookmark`, on a dark rounded square (`#1c1c1e`, thin `#2c2c2e` outline).
Nothing picks the app icon by theme yet, so no icon file is made from it and it doesn't ship (like the light SVG, it
stays out of the build output).

After changing the light SVG, run `sh src/Context.Desktop/Assets/make-icons.sh` on a Mac and commit the three files.
It uses only tools that come with macOS (`sips` renders the SVG and scales it, `iconutil` packs the `.icns`,
`python3` writes the `.ico`). `dotnet build` and `dotnet test` never run it.
