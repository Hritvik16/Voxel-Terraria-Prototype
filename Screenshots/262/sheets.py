#!/usr/bin/env python3
# Task 262: R3 off | on | |diff| x4 sheets per pose, plus the noise floor (off vs a second off still, "fullb": FSR's own
# frame-to-frame change), counts of pixels that differ by > 16 levels, and full-size crops of the largest R3 difference.
# Usage: python3 -I sheets.py <stills dir> <out dir>
import sys, os
import numpy as np
from PIL import Image

src, out = sys.argv[1], sys.argv[2]
os.makedirs(out, exist_ok=True)

def load(name):
    p = os.path.join(src, name)
    return np.asarray(Image.open(p).convert("RGB")).astype(np.int16) if os.path.exists(p) else None

report = []
for pose in ("forest_eye", "dapples", "walk_near"):
    off, on, offb = load(f"{pose}_full_clean.png"), load(f"{pose}_reusesub_on_clean.png"), load(f"{pose}_fullb_clean.png")
    if off is None or on is None:
        report.append(f"{pose}: missing stills"); continue
    d = np.abs(on - off).max(axis=2)
    line = f"{pose}: R3 on vs off: px > 16 levels {100.0 * (d > 16).mean():.2f} %, > 48 {100.0 * (d > 48).mean():.2f} %, mean |d| {d.mean():.2f}"
    if offb is not None:
        n = np.abs(offb - off).max(axis=2)
        line += f"  |  noise floor (off vs off b): > 16 {100.0 * (n > 16).mean():.2f} %, > 48 {100.0 * (n > 48).mean():.2f} %, mean {n.mean():.2f}"
    report.append(line)
    h, w = d.shape
    diff4 = np.clip(d * 4, 0, 255).astype(np.uint8)
    panels = [off.astype(np.uint8), on.astype(np.uint8), np.stack([diff4] * 3, axis=2)]
    if offb is not None:
        panels.append(np.stack([np.clip(n * 4, 0, 255).astype(np.uint8)] * 3, axis=2))
    Image.fromarray(np.concatenate(panels, axis=1)).save(os.path.join(out, f"{pose}_off_on_diff.png"))
    # full-size crop (256 x 256, x2) around the densest R3 difference (box sum of d > 16 on a 32 px grid)
    m = (d > 16).astype(np.int32)
    best, by, bx = -1, 0, 0
    for y in range(0, max(1, h - 256), 32):
        for x in range(0, max(1, w - 256), 32):
            s = int(m[y:y + 256, x:x + 256].sum())
            if s > best: best, by, bx = s, y, x
    crop = [p[by:by + 256, bx:bx + 256] for p in panels[:3]]
    c = Image.fromarray(np.concatenate(crop, axis=1)).resize((256 * 3 * 2, 256 * 2), Image.NEAREST)
    c.save(os.path.join(out, f"{pose}_crop.png"))
    report.append(f"  crop at x {bx} y {by} (256 px, shown x2): {best} px > 16 levels in it")
open(os.path.join(out, "sheets.txt"), "w").write("\n".join(report) + "\n")
print("\n".join(report))
