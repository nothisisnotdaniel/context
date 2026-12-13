# App icon

`context-icon.svg` is the source artwork (job 663, story #662; first drawn in job 655): a closed black book on a white
rounded square (`#ffffff`, thin `#d9d9de` outline), drawn as four filled shapes with no stroke: the cover (`#111111`,
a rounded rectangle), a white page block near its bottom edge, a narrow white spine strip near its left edge and a
magenta (`#e6007e`) bookmark that hangs from the cover's top edge and ends in a notch. Shapes that touch share their
coordinates, and every number is whole. It uses only plain shapes (one `rect` and four `path`s with the ids `cover`,
`pages`, `spine` and `bookmark`): no group, transform, gradient, `<defs>`, text or `class` attributes.
The three icon files are made from it and committed:

- `Context.icns`: the macOS bundle icon (`.github/scripts/macos-app.sh` copies it to `Context.app/Contents/Resources/`).
- `Context.ico`: the Windows exe icon (`ApplicationIcon`), the window icon on Windows and the `Setup.exe` icon (`vpk pack --icon`).
  Sizes 16, 24, 32, 48, 64 and 256, stored as PNG entries.
- `Context.png`: 512x512, the window icon off Windows.

`context-icon-dark.svg` is the dark variant: a white filled shape (`outline`, the cover grown by 24 on every side)
behind the same four book shapes, on a dark rounded square (`#1c1c1e`, thin `#2c2c2e` outline). Nothing picks the app icon by theme yet, so no icon file is made
from it and it doesn't ship (like the light SVG, it stays out of the build output).

After changing the light SVG, run `sh src/Context.Desktop/Assets/make-icons.sh` on a Mac and commit the three files.
It uses only tools that come with macOS (`sips` renders the SVG and scales it, `iconutil` packs the `.icns`,
`python3` writes the `.ico`). `dotnet build` and `dotnet test` never run it.
