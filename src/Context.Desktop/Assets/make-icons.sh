#!/bin/sh
# Makes Context.icns, Context.ico and Context.png from context-icon.svg (macOS only: sips, iconutil, python3), and
# (job 663) Context-base.png and Context-bookmark.png, the two layers the running app paints its accent bookmark from.
# Usage: sh make-icons.sh   (run from any folder; writes next to this script). Commit the five files it writes.
# dotnet build and dotnet test never run it; they use the committed files.
set -eu
here="$(cd "$(dirname "$0")" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

sips -s format png "$here/context-icon.svg" --out "$work/1024.png" >/dev/null
for size in 16 24 32 48 64 128 256 512; do
  sips -z "$size" "$size" "$work/1024.png" --out "$work/$size.png" >/dev/null
done

# macOS bundle icon: the standard iconset sizes, packed by iconutil.
set_dir="$work/Context.iconset"
mkdir "$set_dir"
for size in 16 32 128 256 512; do
  cp "$work/$size.png" "$set_dir/icon_${size}x${size}.png"
  cp "$work/$((size * 2)).png" "$set_dir/icon_${size}x${size}@2x.png"
done
iconutil -c icns "$set_dir" -o "$here/Context.icns"

# Window icon off Windows.
cp "$work/512.png" "$here/Context.png"

# Windows icon: PNG-compressed entries (Windows Vista and later), 256 stored as width byte 0.
python3 -I - "$here/Context.ico" "$work" 16 24 32 48 64 256 <<'PY'
import struct, sys
out, work, sizes = sys.argv[1], sys.argv[2], [int(s) for s in sys.argv[3:]]
images = [open(f"{work}/{s}.png", "rb").read() for s in sizes]
header = struct.pack("<HHH", 0, 1, len(sizes))
offset = 6 + 16 * len(sizes)
entries = b""
for size, data in zip(sizes, images):
    byte = 0 if size >= 256 else size
    entries += struct.pack("<BBBBHHII", byte, byte, 0, 0, 1, 32, len(data), offset)
    offset += len(data)
with open(out, "wb") as f:
    f.write(header + entries + b"".join(images))
PY

# Job 663: the running app's icon layers. AccentIcon paints the theme's accent through Context-bookmark.png's alpha
# over Context-base.png, and painting #e6007e must give Context.png back (within 8 per channel). Three renders made like
# Context.png (1024 px, scaled to 512 by sips) show where the bookmark is: the SVG with a black and with a white
# bookmark, and without it. Where the two bookmark renders are equal and match Context.png, the bookmark doesn't reach
# the pixel: alpha 0, and the base is that render. Elsewhere the white render minus the black one is a first guess at
# the alpha; from the guess outward, each pixel takes the first alpha whose base (Context.png with the fuchsia share
# taken out, kept out of the pink range the tests check) composes within 2 of Context.png, else the closest one. sips'
# scaling can overshoot at the bookmark's sharp points (red above the bookmark's 230; job 670 had one pixel at its
# lower left point, job 687's render none), which no base without pink can give; those pixels keep the closest fit.
# The background is transparent (job 670): there the renders are equal, so the base keeps alpha 0 and the bookmark
# layer is 0.
for layer in 000000 ffffff none; do
  if [ "$layer" = none ]; then
    grep -v 'fill="#e6007e"' "$here/context-icon.svg" >"$work/$layer.svg"
  else
    sed "s/fill=\"#e6007e\"/fill=\"#$layer\"/" "$here/context-icon.svg" >"$work/$layer.svg"
  fi
  sips -s format png "$work/$layer.svg" --out "$work/$layer-1024.png" >/dev/null
  sips -z 512 512 "$work/$layer-1024.png" --out "$work/$layer-512.png" >/dev/null
done
python3 -I - "$work" "$here/Context-base.png" "$here/Context-bookmark.png" <<'PY'
import struct, sys, zlib
work, base_out, mark_out = sys.argv[1], sys.argv[2], sys.argv[3]

def read(path):
    data = open(path, "rb").read()
    pos, idat = 8, b""
    while pos < len(data):
        n, kind = struct.unpack(">I4s", data[pos:pos + 8])
        body = data[pos + 8:pos + 8 + n]
        pos += 12 + n
        if kind == b"IHDR":
            width, height, depth, colour, _, _, interlace = struct.unpack(">IIBBBBB", body)
            assert depth == 8 and colour in (2, 6) and interlace == 0, path
        elif kind == b"IDAT":
            idat += body
    raw, size = zlib.decompress(idat), 4 if colour == 6 else 3
    stride, rows, prev, at = width * size, [], bytearray(width * size), 0
    for _ in range(height):
        kind, line = raw[at], bytearray(raw[at + 1:at + 1 + stride])
        at += 1 + stride
        for x in range(stride):
            a = line[x - size] if x >= size else 0
            b = prev[x]
            c = prev[x - size] if x >= size else 0
            if kind == 1:
                line[x] = (line[x] + a) & 255
            elif kind == 2:
                line[x] = (line[x] + b) & 255
            elif kind == 3:
                line[x] = (line[x] + (a + b) // 2) & 255
            elif kind == 4:
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                line[x] = (line[x] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append([tuple(line[x * size:x * size + size]) + ((255,) if size == 3 else ()) for x in range(width)])
        prev = line
    return rows

def write(path, rows):
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xffffffff)
    raw = b"".join(b"\0" + bytes(v for p in row for v in p) for row in rows)
    head = struct.pack(">IIBBBBB", len(rows[0]), len(rows), 8, 6, 0, 0, 0)
    with open(path, "wb") as f:
        f.write(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", head) + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))

FUCHSIA = (0xe6, 0x00, 0x7e)


def pink(c):
    return c[0] >= 180 and c[1] <= 80 and c[2] >= 80


def compose(b, a):
    # The same integer source-over as AccentIcon.Compose, with the fuchsia accent.
    if a == 0:
        return tuple(b)
    keep = b[3] * (255 - a)
    out = a * 255 + keep
    return tuple((FUCHSIA[i] * a * 255 + b[i] * keep + out // 2) // out for i in range(3)) + ((out + 127) // 255,)


def fit(t, k, p, start):
    best = None
    for a in sorted(range(256), key=lambda v: (abs(v - start), v)):
        if a == 255:
            tries = [p]
        else:
            raw = [min(255, max(0, round((t[i] * 255 - FUCHSIA[i] * a) / (255 - a)))) for i in range(3)]
            tries = [tuple(raw) + (k[3],)]
            if pink(raw):
                tries = [(179, raw[1], raw[2], k[3]), (raw[0], 81, raw[2], k[3]), (raw[0], raw[1], 79, k[3])]
        for b in tries:
            e = max(abs(x - y) for x, y in zip(compose(b, a), t))
            if best is None or e < best[0]:
                best = (e, a, b)
        if best[0] <= 2:
            break
    return best[1], best[2]


black, white, plain, target = (read(f"{work}/{name}.png") for name in ("000000-512", "ffffff-512", "none-512", "512"))
base, mark = [], []
for krow, wrow, prow, trow in zip(black, white, plain, target):
    brow, mrow = [], []
    for k, w, p, t in zip(krow, wrow, prow, trow):
        start = 0 if k == w else round(min(1.0, max(0.0, sum(w[i] - k[i] for i in range(3)) / 765)) * 255)
        a, b = (0, k) if start == 0 and k == t else fit(t, k, p, start)
        brow.append(b)
        mrow.append((0xe6, 0x00, 0x7e, a) if a > 0 else (0, 0, 0, 0))
    base.append(brow)
    mark.append(mrow)
write(base_out, base)
write(mark_out, mark)
PY
