# SPDX-License-Identifier: GPL-3.0-only
"""Draw the Windows images from the logo masters: the icon and the pictures in the installer.

Usage: python design/brand/make-windows-images.py   (needs: pip install cairosvg pillow)
"""
import io
import struct
from pathlib import Path

import cairosvg
from PIL import Image

BRAND = Path(__file__).resolve().parent
ROOT = BRAND.parent.parent
ICON = ROOT / "src/dotnet/Pfc.Desktop/Assets/pfc.ico"
INSTALLER = ROOT / "installer/windows/images"
TILE = "#16181D"

# Sizes for display scaling from 100 to 250 %; Inno Setup takes the best fit.
SMALL = [(55, 55), (64, 68), (83, 80), (92, 97), (110, 106), (119, 123), (138, 140)]
LARGE = [(164, 314), (246, 459), (410, 797)]


def draw(name, height):
    png = cairosvg.svg2png(url=str(BRAND / name), output_height=height * 4, output_width=None, scale=1)
    image = Image.open(io.BytesIO(png)).convert("RGBA")
    return image.resize((round(image.width * height / image.height), height), Image.LANCZOS)


def bitmap_frame(image):
    """One icon image in the classic format: 32-bit pixels, bottom row first, then a 1-bit mask."""
    size = image.width
    flipped = image.transpose(Image.FLIP_TOP_BOTTOM)
    alpha = flipped.getchannel("A").tobytes()
    stride = (size + 31) // 32 * 4
    mask = bytearray(stride * size)
    for i, a in enumerate(alpha):
        if a == 0:
            mask[i // size * stride + i % size // 8] |= 0x80 >> (i % size % 8)
    header = struct.pack("<IiiHHIIiiII", 40, size, size * 2, 1, 32, 0, 0, 0, 0, 0, 0)
    return header + flipped.tobytes("raw", "BGRA") + bytes(mask)


def write_icon():
    # Only the 256 px image is a PNG. Windows expects the smaller ones as bitmaps; parts of it do not show PNG there.
    frames = []
    for size in (16, 20, 24, 32, 40, 48, 64, 128, 256):
        image = draw("icon-small.svg" if size <= 32 else "icon.svg", size)
        if size == 256:
            data = io.BytesIO()
            image.save(data, "PNG", optimize=True)
            frames.append((size, data.getvalue()))
        else:
            frames.append((size, bitmap_frame(image)))
    offset = 6 + 16 * len(frames)
    out = struct.pack("<HHH", 0, 1, len(frames))
    for size, data in frames:
        out += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(data), offset)
        offset += len(data)
    ICON.write_bytes(out + b"".join(data for _, data in frames))


def write_installer_images():
    INSTALLER.mkdir(parents=True, exist_ok=True)
    for name, master, sizes, ground, share in (
        ("small", "icon.svg", SMALL, "#FFFFFF", 1.0),
        ("large", "mark-on-dark.svg", LARGE, TILE, 0.6),
    ):
        for width, height in sizes:
            canvas = Image.new("RGB", (width, height), ground)
            logo = draw(master, min(width, height) if share == 1.0 else round(width * share / 288 * 408))
            canvas.paste(logo, ((width - logo.width) // 2, (height - logo.height) // 2), logo)
            canvas.save(INSTALLER / f"wizard-{name}-{width}x{height}.bmp")


write_icon()
write_installer_images()
