"""Skapar src/Assets/Skarmtidstimer.ico: röd sektor på vit urtavla.

Kör: python3 verktyg/skapa_ikon.py   (kräver Pillow)
"""
import math
import os
from PIL import Image, ImageDraw

RED = (224, 72, 62, 255)
RIM = (70, 70, 70, 255)
TICK = (60, 60, 60, 255)
WHITE = (255, 255, 255, 255)
FRACTION = 40 / 60  # 40 minuter kvar


def render(size: int) -> Image.Image:
    ss = 8  # supersampling för mjuka kanter
    s = size * ss
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    c = s / 2
    pad = s * 0.03
    r = c - pad
    rim = max(s * 0.06, ss * 1.2)
    d.ellipse([c - r, c - r, c + r, c + r], fill=RIM)
    rf = r - rim
    d.ellipse([c - rf, c - rf, c + rf, c + rf], fill=WHITE)

    small = size < 32
    sector_r = rf * (0.92 if small else 0.80)
    # Sektor från kl. 12 moturs (krymper medurs mot noll). PIL: 0° = kl. 3, medurs.
    start = -90 - FRACTION * 360
    d.pieslice([c - sector_r, c - sector_r, c + sector_r, c + sector_r], start, -90, fill=RED)

    if not small:
        n = 12 if size < 64 else 60
        for i in range(n):
            minute = i * (60 // n)
            a = math.radians(minute * 6)
            long = minute % 5 == 0
            r1 = rf * 0.97
            r0 = rf * (0.84 if long else 0.90)
            w = max(int(s * (0.022 if long else 0.010)), ss)
            x0, y0 = c + r0 * math.sin(a), c - r0 * math.cos(a)
            x1, y1 = c + r1 * math.sin(a), c - r1 * math.cos(a)
            d.line([x0, y0, x1, y1], fill=TICK, width=w)
    knob = rf * 0.10
    d.ellipse([c - knob, c - knob, c + knob, c + knob], fill=RIM)
    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    sizes = [256, 128, 64, 48, 32, 24, 16]
    images = [render(sz) for sz in sizes]
    root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
    out = os.path.join(root, "src", "Assets", "Skarmtidstimer.ico")
    images[0].save(out, format="ICO", sizes=[(sz, sz) for sz in sizes], append_images=images[1:])
    images[0].save(os.path.join(root, "verktyg", "ikon-forhandsvisning.png"))
    print("Skrev", out)


if __name__ == "__main__":
    main()
