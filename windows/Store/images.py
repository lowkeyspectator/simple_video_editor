# Draws the pictures that Windows and the Microsoft Store want in a package, from the app's own icon: python3 images.py
# (needs Pillow). Every name and size is from learn.microsoft.com/windows/apps/design/iconography/app-icon-construction
import shutil, sys
from pathlib import Path
from PIL import Image

here = Path(__file__).resolve().parent
sys.dont_write_bytecode = True
sys.path.insert(0, str(here.parent / "App/Assets"))
from icon import draw       # this writes icon.ico and setup.png again too, with the same content

logos = here / "Logos"
shutil.rmtree(logos, ignore_errors=True)
logos.mkdir()

def save(file, width, height, share):
    """The icon in the middle of a clear picture. The share is how much of the picture's height it fills."""
    n = round(height * share)
    n += (height - n) % 2       # so that the edges on both sides are the same
    picture = Image.new("RGBA", (width, height))
    picture.paste(draw(n), ((width - n) // 2, (height - n) // 2))
    picture.save(file, optimize=True)

def scaled(side, percent):
    return int(side * percent / 100 + 0.5)

# There is room around the icon where Windows puts it on a coloured tile, and none where it stands by itself. Microsoft
# doesn't say how much; this is what Visual Studio leaves, as measured in github.com/unoplatform/uno.resizetizer/issues/420
for name, width, height, share in [
    ("Square44x44Logo", 44, 44, 0.75),
    ("Square71x71Logo", 71, 71, 0.5),
    ("Square150x150Logo", 150, 150, 0.33),
    ("Wide310x150Logo", 310, 150, 0.33),
    ("Square310x310Logo", 310, 310, 0.33),
    ("StoreLogo", 50, 50, 1),
]:
    for percent in 100, 125, 150, 200, 400:
        save(logos / f"{name}.scale-{percent}.png", scaled(width, percent), scaled(height, percent), share)

# For the taskbar, the Start menu and File Explorer: on a tile, and by itself on a dark and on a light background.
for n in 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256:
    for form, share in ("", 0.75), ("_altform-unplated", 1), ("_altform-lightunplated", 1):
        save(logos / f"Square44x44Logo.targetsize-{n}{form}.png", n, n, share)

# This one isn't part of the package. It is uploaded in Partner Center, for the app's page in the Store.
save(here / "store-page-icon.png", 300, 300, 1)
