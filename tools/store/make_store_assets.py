#!/usr/bin/env python3
"""Generates every Store logo and tile into StoreAssets/ from Assets/logo.png (needs Pillow). Run from the repo root: python tools/store/make_store_assets.py
Transparent backgrounds, the logo centred and never cropped. Scale variants .scale-100/125/150/200/400, target sizes for the taskbar and Start list."""
from pathlib import Path
from PIL import Image
ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "StoreAssets"; OUT.mkdir(exist_ok=True)
logo = Image.open(ROOT / "Assets/logo.png").convert("RGBA")
SCALES = {100: 1.0, 125: 1.25, 150: 1.5, 200: 2.0, 400: 4.0}
# name -> (width, height at 100%, share of the shorter side the logo may fill)
ASSETS = {"Square44x44Logo": (44, 44, 1.0), "Square150x150Logo": (150, 150, 0.8), "Wide310x150Logo": (310, 150, 0.8),
          "StoreLogo": (50, 50, 1.0), "SplashScreen": (620, 300, 0.6), "SmallTile": (71, 71, 0.9), "LargeTile": (310, 310, 0.8)}

def make(w, h, share):
    side = int(min(w, h) * share)
    img = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    l = logo.resize((side, side), Image.LANCZOS)
    img.paste(l, ((w - side) // 2, (h - side) // 2), l)
    return img

n = 0
for name, (w, h, share) in ASSETS.items():
    for sc, f in SCALES.items():
        make(round(w * f), round(h * f), share).save(OUT / f"{name}.scale-{sc}.png"); n += 1
    make(w, h, share).save(OUT / f"{name}.png"); n += 1     # exact path named in the manifest
for t in (16, 24, 32, 48, 256):                              # taskbar / Start list / Alt+Tab
    for suffix in ("", "_altform-unplated"):
        make(t, t, 1.0).save(OUT / f"Square44x44Logo.targetsize-{t}{suffix}.png"); n += 1
print(f"{n} files in {OUT}")
