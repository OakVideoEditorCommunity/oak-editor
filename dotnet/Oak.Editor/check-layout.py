"""Compare active panel geometry with the 1600 x 900 design, excluding video planes."""
from pathlib import Path
import sys

from PIL import Image


def regions(path):
    with Image.open(path) as original:
        image = original.convert("RGB").resize((1600, 900))
    def blue(x, y):
        r, g, b = image.getpixel((x, y))
        return b - r > 64 and b > 140 and g - r > 20

    tops = [y for y in range(1, 570) if not blue(10, y - 1)
            and all(blue(10, y + d) for d in range(15))]
    if len(tops) != 2:
        raise SystemExit(f"Cannot locate viewer and timeline headers in {path}: {tops}")
    rows = []
    for y in tops:
        starts = [x for x in range(1, 1580) if not blue(x - 1, y + 2)
                  and all(blue(x + d, y + 2) for d in range(16))]
        height = next(d for d in range(1, 60) if not blue(10, y + d))
        rows.append((starts, height, y))
    if len(rows[0][0]) != 3 or len(rows[1][0]) != 1:
        raise SystemExit(f"Panel count mismatch in {path}: {rows}")
    # The reference includes window decorations. Our render target begins at the menu.
    return rows[0][0] + [rows[0][1], rows[1][0][0], rows[1][1], rows[1][2]]


reference = regions(Path(__file__).resolve().parents[2] / "design/Oak-UI设计图-主界面-效果栈版.png")
actual = regions(sys.argv[1])
print(f"panel anchors: reference={reference} actual={actual}")
if any(abs(a - b) > 5 for a, b in zip(reference, actual, strict=True)):
    raise SystemExit("Panel geometry differs by more than 5 logical pixels")


def transport(path):
    with Image.open(path) as original:
        image = original.convert("RGB").resize((1600, 900))
    # Look for five button faces per viewer. Ignore the icons and antialiased corners.
    for y in range(447, 458):
        starts = []
        previous = False
        for x in range(90, 835):
            rgb = image.getpixel((x, y))
            face = rgb in ((51, 51, 51), (53, 112, 173))
            if face and not previous:
                start = x
            elif previous and not face and x - start >= 16:
                starts.append((x + start) / 2)
            previous = face
        if len(starts) == 10:
            for i in (2, 7):
                if image.getpixel((int(starts[i]), y)) != (53, 112, 173):
                    raise SystemExit(f"Play control color mismatch in {path}")
            return starts + [y]
    raise SystemExit(f"Cannot locate transport buttons in {path}")


expected = transport(Path(__file__).resolve().parents[2] / "design/Oak-UI设计图-主界面-效果栈版.png")
observed = transport(sys.argv[1])
print(f"transport: reference={expected} actual={observed}")
if any(abs(a - b) > 4 for a, b in zip(expected, observed, strict=True)):
    raise SystemExit("Transport controls differ by more than 4 logical pixels")
