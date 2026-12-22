# Draws the app's icon: python3 icon.py (needs Pillow). The same picture as on the Mac, without the empty edge
# macOS wants, and with a bigger circle at small sizes so it stays readable in the taskbar.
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
    r = s * (0.34 if small else 0.285)
    pen.ellipse((s / 2 - r, s / 2 - r, s / 2 + r, s / 2 + r), fill=(255, 209, 48))
    a = r / 0.25
    pen.polygon([(s / 2 + a * dx, s / 2 + a * dy) for dx, dy in ((-0.075, -0.125), (-0.075, 0.125), (0.14, 0))], fill="black")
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
