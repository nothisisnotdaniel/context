# App icon

`context-icon.svg` is the source artwork (job 655, story #646): a black book (`#111111`) with a magenta (`#e6007e`)
bookmark hanging from the top of its body, a white page slot above the body, then a white gap and a black outline
around the whole book, on a white rounded square (`#ffffff`, thin `#d9d9de` outline). Since job 663 (story #662) a
white outline as high as the white gap (22) also runs along the top edge of the front cover, under the page's black
border: on the right it joins the gap round the cover's top-right corner, on the left it ends in a round cap 26 before
the spine (the book's left side). It is a filled path drawn after the body, before the bookmark. The file uses only
plain shapes (one `rect` and eight `path`s in a `g`): no gradient, no `<defs>`, no text, no `class` attributes.
The three icon files are made from it and committed:

- `Context.icns`: the macOS bundle icon (`.github/scripts/macos-app.sh` copies it to `Context.app/Contents/Resources/`).
- `Context.ico`: the Windows exe icon (`ApplicationIcon`), the window icon on Windows and the `Setup.exe` icon (`vpk pack --icon`).
  Sizes 16, 24, 32, 48, 64 and 256, stored as PNG entries.
- `Context.png`: 512x512, the window icon off Windows.

`context-icon-dark.svg` is the dark variant: the same book, page slot and bookmark with a white outline (26, and
a top outline as high) on a dark rounded square (`#1c1c1e`, thin `#2c2c2e` outline). Nothing picks the app icon by theme yet, so no icon file is made
from it and it doesn't ship (like the light SVG, it stays out of the build output).

After changing the light SVG, run `sh src/Context.Desktop/Assets/make-icons.sh` on a Mac and commit the three files.
It uses only tools that come with macOS (`sips` renders the SVG and scales it, `iconutil` packs the `.icns`,
`python3` writes the `.ico`). `dotnet build` and `dotnet test` never run it.
