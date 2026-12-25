"""Draws the icon: three voices on a timeline, handing over at the playhead. Needs Pillow."""
import math, pathlib
from PIL import Image, ImageDraw

root = pathlib.Path(__file__).resolve().parent.parent
S = 4096                       # drawn large, then made smaller
image = Image.new("RGBA", (S, S))
draw = ImageDraw.Draw(image)
edge = S * 6 // 100
draw.rounded_rectangle((edge, edge, S - edge, S - edge), S * 20 // 100, fill="#1A1104", outline="#FFB000", width=S * 25 // 1000)

left, right, middle = S * 0.17, S * 0.83, S * 0.5
lanes = [(0.30, "#FFB000"), (0.50, "#E08A1E"), (0.70, "#FFCB66")]
bars = 11
step = (right - left) / bars
for lane, (y, colour) in enumerate(lanes):
    for i in range(bars):
        share = (i + 0.5) / bars
        # The first fades out, the last fades in, the middle one goes through.
        level = (1 - share, 0.75, share)[lane]
        height = S * 0.085 * max(0.13, level) * (0.62 + 0.38 * abs(math.sin(i * 1.9 + lane * 1.3)))
        x = left + step * (i + 0.5)
        draw.rounded_rectangle((x - step * 0.31, S * y - height, x + step * 0.31, S * y + height), step * 0.3, fill=colour)
draw.rounded_rectangle((middle - S * 0.011, S * 0.155, middle + S * 0.011, S * 0.845), S * 0.011, fill="#FFF3D6")
draw.polygon([(middle - S * 0.05, S * 0.145), (middle + S * 0.05, S * 0.145), (middle, S * 0.215)], fill="#FFF3D6")

big = image.resize((1024, 1024), Image.LANCZOS)
big.resize((256, 256), Image.LANCZOS).save(root / "docs/images/icon.png", optimize=True)
big.save(root / "src/SidMixMe.Gui/Assets/icon.ico", sizes=[(n, n) for n in (16, 24, 32, 48, 64, 128, 256)])
big.save(root / "packaging/icon.icns")
