#!/usr/bin/env python3
"""Generates the Inno Setup wizard images for MOVE IT (dark brand picture: soft blue / violet / rose glow, rings and stars; the right side of the installer follows the Windows light / dark mode).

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
    img = glow(W, H, [(0.18, 0.14, 0.40, BLUE, 0.50), (1.0, 0.52, 0.34, VIOLET, 0.36), (0.05, 1.0, 0.40, ROSE, 0.30)])
    d0 = ImageDraw.Draw(img, "RGBA")
    # thin rings around the logo (the "everything moves in orbit" feeling) and a few stars
    cx, cy = W // 2, int(H * 0.30)
    for k, r in enumerate((0.34, 0.52, 0.72)):
        rr = int(W * r)
        d0.ellipse([cx - rr, cy - rr, cx + rr, cy + rr], outline=(255, 255, 255, 34 - k * 9), width=max(2, S))
    import random
    rnd = random.Random(7)
    for _ in range(46):
        sx, sy = rnd.randint(0, W), rnd.randint(0, int(H * 0.8))
        sr = rnd.choice((1, 1, 2)) * S // 2 + 1
        d0.ellipse([sx - sr, sy - sr, sx + sr, sy + sr], fill=(255, 255, 255, rnd.randint(40, 120)))
    lg = logo(int(W * 0.60))
    x = (W - lg.width) // 2
    y = int(H * 0.30) - lg.height // 2
    halo = Image.new("L", (W, H), 0)
    ImageDraw.Draw(halo).ellipse([x - lg.width * 0.25, y - lg.width * 0.25, x + lg.width * 1.25, y + lg.width * 1.25], fill=90)
    halo = halo.filter(ImageFilter.GaussianBlur(lg.width * 0.28))
    img = Image.composite(Image.new("RGB", (W, H), BLUE), img, halo)
    img.paste(lg, (x, y), lg)
    d = ImageDraw.Draw(img)
    f1, f2, f3 = font(FONTS, int(W * 0.17)), font(FONTS_REG, int(W * 0.066)), font(FONTS, int(W * 0.05))
    t = "MOVE IT"
    tw = d.textlength(t, font=f1)
    ty = y + lg.height + int(H * 0.06)
    d.text(((W - tw) / 2, ty), t, font=f1, fill=(247, 248, 252))
    for i, line in enumerate(("Move everything", "between any device.")):
        lw = d.textlength(line, font=f2)
        d.text(((W - lw) / 2, ty + int(W * 0.235) + i * int(W * 0.092)), line, font=f2, fill=(196, 203, 218))
    # three small "pills" at the bottom: where it runs
    labels = ("Windows", "Android")
    pw, ph = int(W * 0.36), int(W * 0.095)
    gap = int(W * 0.04)
    x0 = (W - (pw * 2 + gap)) // 2
    py = int(H * 0.90)
    for i, lab in enumerate(labels):
        px = x0 + i * (pw + gap)
        d.rounded_rectangle([px, py, px + pw, py + ph], radius=ph // 2, fill=(255, 255, 255, 0), outline=(170, 200, 255), width=max(2, S))
        lw = d.textlength(lab, font=f3)
        d.text((px + (pw - lw) / 2, py + (ph - f3.size) / 2 - S), lab, font=f3, fill=(255, 255, 255))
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
