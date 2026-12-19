#!/usr/bin/env python3
# SPDX-License-Identifier: GPL-3.0-only
"""Make the Nebula Launcher placeholder icon files.

This script needs Pillow (pip install pillow).
Run it from the repository root:

    python scripts/make_placeholder_icon.py

It writes:
  program_info/prismlauncher.ico
  program_info/org.prismlauncher.PrismLauncher_256.png

The design matches program_info/org.prismlauncher.PrismLauncher.svg.
It is a temporary icon. Replace it when the final logo is ready.
"""

from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
INFO = ROOT / "program_info"
SIZES = [16, 24, 32, 48, 64, 128, 256]


def make_icon(size: int) -> Image.Image:
    # Draw at 8x size, then shrink for smooth edges.
    scale = 8
    big = size * scale
    img = Image.new("RGBA", (big, big), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    # Diagonal purple to blue gradient on a rounded square.
    grad = Image.new("RGBA", (big, big))
    px = grad.load()
    for y in range(big):
        for x in range(big):
            t = (x + y) / (2 * (big - 1))
            r = int(0x7C + (0x25 - 0x7C) * t)
            g = int(0x3A + (0x63 - 0x3A) * t)
            b = int(0xED + (0xEB - 0xED) * t)
            px[x, y] = (r, g, b, 255)

    mask = Image.new("L", (big, big), 0)
    mdraw = ImageDraw.Draw(mask)
    margin = big * 2 / 48
    radius = big * 10 / 48
    mdraw.rounded_rectangle(
        (margin, margin, big - margin, big - margin), radius=radius, fill=255
    )
    img.paste(grad, (0, 0), mask)

    # White letter "N".
    def p(x: float, y: float) -> tuple[int, int]:
        return (round(big * x / 48), round(big * y / 48))

    n = [
        p(14, 35), p(14, 13), p(19.2, 13), p(28.8, 27.2),
        p(28.8, 13), p(34, 13), p(34, 35), p(28.8, 35),
        p(19.2, 20.8), p(19.2, 35),
    ]
    draw.polygon(n, fill=(255, 255, 255, 255))

    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    icons = [make_icon(s) for s in SIZES]
    icons[-1].save(INFO / "prismlauncher.ico", format="ICO", sizes=[(s, s) for s in SIZES])
    icons[-1].save(INFO / "org.prismlauncher.PrismLauncher_256.png", format="PNG")
    print("Wrote placeholder icon files to", INFO)


if __name__ == "__main__":
    main()
