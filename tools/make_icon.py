"""Rebuild the Windows icon from the supplied square logo PNG.

The master logo lives at Assets/app-256.png (1024x1024).  Keeping the ICO
derived from that file avoids a second, hand-drawn icon drifting out of sync.
"""
from pathlib import Path

from PIL import Image

ASSETS = Path(__file__).resolve().parents[1] / "src" / "StickyTools.App" / "Assets"
MASTER = ASSETS / "app-256.png"
ICO = ASSETS / "app.ico"
SIZES = [(16, 16), (20, 20), (24, 24), (32, 32), (40, 40), (48, 48),
         (64, 64), (128, 128), (256, 256)]

if not MASTER.exists():
    raise SystemExit(f"Missing master logo: {MASTER}")

image = Image.open(MASTER).convert("RGBA")
image.save(ICO, format="ICO", sizes=SIZES)
print(f"Wrote {ICO} ({ICO.stat().st_size:,} bytes) from {MASTER.name}")
