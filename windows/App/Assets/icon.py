# Draws the app's icon: python3 icon.py (needs Pillow). The same picture as on the Mac, without the empty edge
# macOS wants: an H for Highlights, made of the two trimming handles with a play sign between them. Small sizes, as in
# the taskbar, get a bigger mark whose edges lie on whole pixels.
import io, struct
from pathlib import Path
from PIL import Image, ImageDraw

def draw(n):
    k = 8 if n > 64 else 16
    s = n * k
    small = n <= 32
    inset, corner = 0 if small else s * 0.03, s * 0.21
    top, bottom, ink = (255, 216, 74), (255, 165, 31), (26, 25, 32)
    fade = Image.linear_gradient("L").resize((s, s))
    face = Image.composite(Image.new("RGB", (s, s), bottom), Image.new("RGB", (s, s), top), fade)
    shape = Image.new("L", (s, s), 0)
    ImageDraw.Draw(shape).rounded_rectangle((inset, inset, s - 1 - inset, s - 1 - inset), corner, fill=255)
    pen = ImageDraw.Draw(face)
    if small:
        side, wide, high = round(n * 0.14), round(n * 0.165), round(n * 0.18)      # in pixels of the finished icon
        gap = max(1, round(n * 0.05))
        left, right, up, down = side, n - side, high, n - high
        round_bar, edge = wide * 0.4, n * 0.02
        start, end, tall = side + wide + gap, n - side - wide - gap, n * 0.19
    else:
        u = n / 1024 * 0.97      # measured in 1024ths, like the drawing of the Mac's icon
        at = lambda v: n / 2 + (v - 512) * u
        left, right, up, down, wide = at(174), at(850), at(212), at(812), 148 * u
        round_bar, edge = 74 * u, 36 * u
        start, end, tall = at(362), at(662), 134 * u + edge
    for x in left, right - wide:
        pen.rounded_rectangle((x * k, up * k, (x + wide) * k - 1, down * k - 1), round_bar * k, fill=ink)
    # A triangle with round corners: a circle at each corner, and everything between them.
    corners = [(start + edge, n / 2 - tall + edge), (end - edge, n / 2), (start + edge, n / 2 + tall - edge)]
    corners = [(x * k, y * k) for x, y in corners]
    e = edge * k
    for x, y in corners:
        pen.ellipse((x - e, y - e, x + e, y + e), fill=ink)
    pen.polygon(corners, fill=ink)
    pen.line(corners + corners[:1], fill=ink, width=round(2 * e))
    face.putalpha(shape)
    return face.resize((n, n), Image.Resampling.LANCZOS)

def entry(image):
    if image.width == 256:
        out = io.BytesIO()
        image.save(out, "PNG", optimize=True)
        return out.getvalue()
    n = image.width
    pixels = image.transpose(Image.Transpose.FLIP_TOP_BOTTOM).tobytes("raw", "BGRA")
    mask = bytes(((n + 31) // 32 * 4) * n)
    return struct.pack("<IiiHHIIiiII", 40, n, n * 2, 1, 32, 0, len(pixels) + len(mask), 0, 0, 0, 0) + pixels + mask

sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
data = [entry(draw(n)) for n in sizes]
at = 6 + 16 * len(sizes)
head = struct.pack("<HHH", 0, 1, len(sizes))
for n, d in zip(sizes, data):
    head += struct.pack("<BBBBHHII", n % 256, n % 256, 0, 0, 1, 32, len(d), at)
    at += len(d)
here = Path(__file__).resolve()
here.with_name("icon.ico").write_bytes(head + b"".join(data))
draw(256).save(here.parents[2] / "setup.png", optimize=True)       # for the installer's window
