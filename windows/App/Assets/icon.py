# Draws the app's icon: python3 icon.py (needs Pillow). The same picture as on the Mac, without the empty edge
# macOS wants: the yellow trimming frame around a play sign, on a dark film strip. Small sizes, as in the taskbar, get
# a bigger and plainer drawing, without the strip and the grips.
import io, struct
from pathlib import Path
from PIL import Image, ImageChops, ImageDraw

def draw(n):
    k = 8 if n > 64 else 16
    s = n * k
    small = n <= 32
    inset, corner = 0 if small else s * 0.03, s * 0.21
    box = (inset, inset, s - 1 - inset, s - 1 - inset)
    top, bottom = (61, 61, 69), (23, 23, 28)
    fade = Image.linear_gradient("L").resize((s, s))
    face = Image.composite(Image.new("RGB", (s, s), bottom), Image.new("RGB", (s, s), top), fade)
    shape = Image.new("L", (s, s), 0)
    ImageDraw.Draw(shape).rounded_rectangle(box, corner, fill=255)
    # A thin light edge keeps the dark square visible on a dark taskbar.
    edge = Image.new("L", (s, s), 0)
    ImageDraw.Draw(edge).rounded_rectangle(box, corner, outline=46, width=max(k, round(s * 0.012)))
    face = Image.composite(Image.new("RGB", (s, s), "white"), face, ImageChops.multiply(edge, shape))
    pen = ImageDraw.Draw(face)
    yellow, dark = (255, 209, 48), (36, 36, 42)
    def block(x, y, w, h, r, color):      # measured in 1024ths, like the drawing of the Mac's icon
        u = s / 1024
        pen.rounded_rectangle((x * u, y * u, (x + w) * u - 1, (y + h) * u - 1), r * u, fill=color)
    if small:
        # Whole pixels, so that the lines stay sharp.
        p = 1024 / n
        side, line = max(2, round(n * 0.125)) * p, max(1, round(n * 0.07)) * p
        x, y = round(n * 0.11) * p, round(n * 0.18) * p
        block(x, y, 1024 - 2 * x, 1024 - 2 * y, 90, yellow)
        block(x + side, y + line, 1024 - 2 * (x + side), 1024 - 2 * (y + line), 20, dark)
        size, edge = 150, 30
    else:
        for x in -200, 884:
            block(x, 312, 340, 400, 36, (86, 86, 98))
        block(172, 242, 680, 540, 72, yellow)
        block(276, 294, 472, 436, 28, dark)
        for x in 212, 788:
            block(x, 431, 24, 162, 12, dark)
        size, edge = 88, 21
    # A triangle with round corners: a circle at each corner, and everything between them.
    u = s / 1024
    corners = [(512 - size * 0.68, 512 - size), (512 + size * 1.05, 512), (512 - size * 0.68, 512 + size)]
    for x, y in corners:
        pen.ellipse(((x - edge) * u, (y - edge) * u, (x + edge) * u, (y + edge) * u), fill="white")
    pen.polygon([(x * u, y * u) for x, y in corners], fill="white")
    pen.line([(x * u, y * u) for x, y in corners + corners[:1]], fill="white", width=round(2 * edge * u))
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
Path(__file__).with_name("icon.ico").write_bytes(head + b"".join(data))
