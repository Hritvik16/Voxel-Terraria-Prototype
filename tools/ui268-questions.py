#!/usr/bin/env python3
"""Task 268: one picture per owner look question, from Screenshots/268/{before,after}.
Q1's blue and green panels are mock-up recolours of the real amber still.
Usage: python3 -I tools/ui268-questions.py Screenshots/268"""
import sys
from PIL import Image, ImageDraw, ImageFont

root = sys.argv[1]
try:
    font = ImageFont.truetype("/System/Library/Fonts/Helvetica.ttc", 24)
except OSError:
    font = ImageFont.load_default()

def load(p):
    return Image.open(f"{root}/{p}.png").convert("RGB")

def row(out, tiles, w):
    """tiles: (label, image); each scaled to width w, side by side."""
    tiles = [(l, im.resize((w, round(im.height * w / im.width)), Image.LANCZOS)) for l, im in tiles]
    s = Image.new("RGB", (len(tiles) * (w + 10) - 10, max(t.height for _, t in tiles) + 36), (20, 22, 28))
    d = ImageDraw.Draw(s)
    for i, (l, t) in enumerate(tiles):
        d.text((i * (w + 10) + 6, 5), l, fill=(255, 255, 255), font=font)
        s.paste(t, (i * (w + 10), 36))
    s.save(f"{root}/{out}.png")

def recolour(im, rgb):
    out = im.copy()
    px = out.load()
    for y in range(out.height):
        for x in range(out.width):
            r, g, b = px[x, y]
            # amber pixels only: strong red, mid green, little blue
            if r > 200 and 150 < g < 225 and b < 120:
                k = r / 255
                px[x, y] = tuple(int(c * k) for c in rgb)
    return out

f6 = load("after/06_f6_settings").crop((560, 126, 1360, 726))
row("q1_accent", [("A  amber (built)", f6), ("B  sky blue (mock-up)", recolour(f6, (96, 190, 255))),
                  ("C  green (mock-up)", recolour(f6, (130, 220, 120)))], 640)
corner = (1440, 0, 1920, 300)
row("q2_minimap", [("A  small, no text (built)", load("after/02_play").crop(corner)),
                   ("B  old size + position line", load("before/02_play").crop(corner))], 640)
low = (560, 880, 1360, 1080)
row("q3_bars", [("full health: no bar", load("after/02_play").crop(low)),
                ("hurt: health bar", load("after/12_low_health").crop(low)),
                ("climbing: stamina + hint", load("after/10_climbing").crop(low))], 640)
row("q4_start", [("A  built (+ 3.5 s key hint, not in still)", load("after/01_start")), ("B  key list open (old)", load("before/01_start"))], 800)
print("q1_accent q2_minimap q3_bars q4_start written to " + root)
