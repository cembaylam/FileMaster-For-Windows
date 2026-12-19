# Builds Assets\FileMaster.ico and Assets\FileMaster.png from the macOS app's icon so both versions share one icon.
# The macOS repo (github.com/cembaylam/FileMaster) is the source of truth: scripts/make-icon.swift -> Resources/AppIcon.icns.
# Usage:  python -I tools\make-icon.py <path to AppIcon.icns>
import io, struct, sys
from pathlib import Path
from PIL import Image

icns = Path(sys.argv[1]).read_bytes()
assert icns[:4] == b'icns'
best = None
i = 8
while i < len(icns):
    kind, size = icns[i:i + 4], struct.unpack('>I', icns[i + 4:i + 8])[0]
    data = icns[i + 8:i + size]
    if data.startswith(b'\x89PNG'):
        img = Image.open(io.BytesIO(data))
        if best is None or img.width > best.width:
            best = img.convert('RGBA')
    i += size

# macOS icons sit inside ~10% transparent padding (Apple's icon grid). Windows tiles expect the art to fill the square,
# so crop to the visible shape (plus a small margin) or the icon looks shrunken in the taskbar next to other apps.
left, top, right, bottom = best.getchannel('A').point(lambda a: 255 if a > 8 else 0).getbbox()
side = max(right - left, bottom - top)
margin = round(side * 0.02)
cx, cy = (left + right) / 2, (top + bottom) / 2
half = side / 2 + margin
art = best.crop((round(cx - half), round(cy - half), round(cx + half), round(cy + half)))

assets = Path(__file__).resolve().parent.parent / 'Assets'
art.resize((512, 512), Image.LANCZOS).save(assets / 'FileMaster.png')
sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
art.resize((256, 256), Image.LANCZOS).save(assets / 'FileMaster.ico', sizes=[(s, s) for s in sizes])
print(f'source {best.width}px, art {art.width}px -> {assets / "FileMaster.ico"} ({len(sizes)} sizes), FileMaster.png')
