#!/usr/bin/env python3
"""Generates the Inno Setup wizard images for MOVE IT (dark background, soft blue / violet / rose glow like the website hero).

Run from the repo root:   python tools/make_wizard_images.py
Needs:                    pip install pillow
Writes (24-bit BMP):      Assets/wizard-100.bmp  wizard-125.bmp  wizard-150.bmp  wizard-200.bmp          (large image)
                          Assets/wizard-small-100.bmp wizard-small-125.bmp wizard-small-150.bmp wizard-small-200.bmp
The sizes are the ones Inno Setup 6 uses for 100 / 125 / 150 / 200 % display scaling.
Commit the generated files: the installer build does not need Python.
"""
import os, sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ASSETS = os.path.join(ROOT, "Assets")
BG = (11, 11, 16)                      # #0B0B10, same near-black as the installer window (installer.iss BgColor)
BLUE, VIOLET, ROSE = (59, 130, 246), (139, 92, 246), (244, 63, 94)

LARGE = {100: (164, 314), 125: (192, 386), 150: (246, 459), 200: (328, 604)}
SMALL = {100: (55, 55), 125: (64, 68), 150: (83, 80), 200: (110, 106)}

FONTS = ["Geist-Bold.ttf", "Inter-Bold.otf", "/usr/share/fonts/opentype/inter/Inter-Bold.otf", "C:/Windows/Fonts/segoeuib.ttf",
         "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"]
FONTS_REG = ["Geist-Regular.ttf", "Inter-Regular.otf", "/usr/share/fonts/opentype/inter/Inter-Regular.otf", "C:/Windows/Fonts/segoeui.ttf",
             "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"]


def font(candidates, size):
    for c in candidates:
        try:
            return ImageFont.truetype(c, size)
        except Exception:
            pass
    return ImageFont.load_default()


def glow(w, h, spots):
    """spots: (cx, cy, radius, colour, strength) as fractions of the image; returns an RGB image with blurred coloured light on BG."""
    layer = Image.new("RGB", (w, h), BG)
    for cx, cy, r, col, a in spots:
        blob = Image.new("L", (w, h), 0)
        d = ImageDraw.Draw(blob)
        rr = r * max(w, h)
        d.ellipse([cx * w - rr, cy * h - rr, cx * w + rr, cy * h + rr], fill=int(255 * a))
        blob = blob.filter(ImageFilter.GaussianBlur(rr * 0.55))
        layer = Image.composite(Image.new("RGB", (w, h), col), layer, blob)
    return layer


def logo(px):
    im = Image.open(os.path.join(ASSETS, "logo.png")).convert("RGBA")
    return im.resize((px, px), Image.LANCZOS)


def large(scale, size):
    w, h = size
    S = 3                                                    # draw 3x bigger, then shrink: smooth edges
    W, H = w * S, h * S
    img = glow(W, H, [(0.18, 0.12, 0.34, BLUE, 0.42), (1.0, 0.55, 0.30, VIOLET, 0.30), (0.1, 1.0, 0.34, ROSE, 0.26)])
    lg = logo(int(W * 0.46))
    x = (W - lg.width) // 2
    y = int(H * 0.17)
    halo = Image.new("L", (W, H), 0)
    ImageDraw.Draw(halo).ellipse([x - lg.width * 0.2, y - lg.width * 0.2, x + lg.width * 1.2, y + lg.width * 1.2], fill=55)
    halo = halo.filter(ImageFilter.GaussianBlur(lg.width * 0.25))
    img = Image.composite(Image.new("RGB", (W, H), BLUE), img, halo)
    img.paste(lg, (x, y), lg)
    d = ImageDraw.Draw(img)
    f1, f2 = font(FONTS, int(W * 0.15)), font(FONTS_REG, int(W * 0.062))
    t = "MOVE IT"
    tw = d.textlength(t, font=f1)
    ty = y + lg.height + int(H * 0.05)
    d.text(((W - tw) / 2, ty), t, font=f1, fill=(245, 246, 250))
    for i, line in enumerate(("Move everything", "between any device.")):
        lw = d.textlength(line, font=f2)
        d.text(((W - lw) / 2, ty + int(W * 0.21) + i * int(W * 0.085)), line, font=f2, fill=(185, 192, 208))
    d.rounded_rectangle([int(W * 0.30), int(H * 0.93), int(W * 0.70), int(H * 0.93) + max(3, S * 2)], radius=S * 2, fill=BLUE)   # thin colour line
    return img.resize((w, h), Image.LANCZOS)


def small(scale, size):
    w, h = size
    S = 4
    W, H = w * S, h * S
    img = glow(W, H, [(0.15, 0.15, 0.40, BLUE, 0.45), (0.95, 0.95, 0.35, VIOLET, 0.32)])
    side = int(min(W, H) * 0.78)
    lg = logo(side)
    img.paste(lg, ((W - side) // 2, (H - side) // 2), lg)
    return img.resize((w, h), Image.LANCZOS)


def main():
    for sc, size in LARGE.items():
        p = os.path.join(ASSETS, f"wizard-{sc}.bmp"); large(sc, size).convert("RGB").save(p, "BMP"); print("wrote", p, size)
    for sc, size in SMALL.items():
        p = os.path.join(ASSETS, f"wizard-small-{sc}.bmp"); small(sc, size).convert("RGB").save(p, "BMP"); print("wrote", p, size)


if __name__ == "__main__":
    sys.exit(main())
