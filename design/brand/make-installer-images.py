# SPDX-License-Identifier: GPL-3.0-only
"""Draw the pictures in the windows of the Windows installer from the logo masters.

Usage: python design/brand/make-installer-images.py   (needs: pip install cairosvg pillow)
"""
import io
from pathlib import Path

import cairosvg
from PIL import Image

BRAND = Path(__file__).resolve().parent
OUT = BRAND.parent.parent / "installer/windows/images"

# Sizes for display scaling from 100 to 250 %; Inno Setup takes the best fit.
SMALL = [(55, 55), (64, 68), (83, 80), (92, 97), (110, 106), (119, 123), (138, 140)]
LARGE = [(164, 314), (246, 459), (410, 797)]


def draw(name, height):
    png = cairosvg.svg2png(url=str(BRAND / name), output_height=height * 4)
    image = Image.open(io.BytesIO(png)).convert("RGBA")
    return image.resize((round(image.width * height / image.height), height), Image.LANCZOS)


def write(name, size, ground, logo):
    canvas = Image.new("RGB", size, ground)
    canvas.paste(logo, ((size[0] - logo.width) // 2, (size[1] - logo.height) // 2), logo)
    canvas.save(OUT / f"wizard-{name}-{size[0]}x{size[1]}.bmp")


OUT.mkdir(parents=True, exist_ok=True)
for size in SMALL:  # top right in every window, on white
    write("small", size, "#FFFFFF", draw("icon.svg", round(min(size) * 0.86)))
for size in LARGE:  # the left side of the last window
    write("large", size, "#16181D", draw("mark-on-dark.svg", round(size[0] * 0.6 / 288 * 408)))
