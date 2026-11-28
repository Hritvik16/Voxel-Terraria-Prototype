#!/usr/bin/env python3
"""tools/shimmer270_proposals.py <Screenshots/270 dir> -- task 270: one labelled picture per fix proposal
(prop1_skyfill.png, prop2_grain.png, prop3_shadowedge.png), built from the heat images tools/shimmer270.py copied there.
Each panel: label on top; panels side by side at half size (960x540)."""
import sys, os
from PIL import Image, ImageDraw

d = sys.argv[1]
W, H = 960, 540


def panel(fn, label):
    p = os.path.join(d, fn)
    im = Image.open(p).convert("RGB").resize((W, H)) if os.path.exists(p) else Image.new("RGB", (W, H), (60, 0, 0))
    dr = ImageDraw.Draw(im)
    dr.rectangle([0, 0, W, 22], fill=(0, 0, 0))
    dr.text((6, 5), label if os.path.exists(p) else "MISSING " + fn, fill=(255, 204, 85))
    return im


def sheet(name, rows):
    cols = max(len(r) for r in rows)
    out = Image.new("RGB", (cols * W, len(rows) * H), (17, 17, 17))
    for y, r in enumerate(rows):
        for x, (fn, label) in enumerate(r):
            out.paste(panel(fn, label), (x * W, y * H))
    out.save(os.path.join(d, name))
    print("wrote", name)


sheet("prop1_skyfill.png", [
    [("walk_near_16deg_play_ref.jpg", "walk_near 16 deg: the frame (play)"),
     ("walk_near_16deg_play_still_heat.png", "play, still: faint red over ALL the shaded ground = sky fill noise"),
     ("walk_near_16deg_skyfill0_still_heat.png", "sky fill off: the shade goes quiet (and black: the fill is what lights it)")]])
sheet("prop2_grain.png", [
    [("town_16deg_play_still_heat.png", "town 16 deg play, still: red band on the mid-distance grass"),
     ("town_16deg_j0_still_heat.png", "zero FSR jitter: band gone"),
     ("town_16deg_native_still_heat.png", "native 1080, no upscaler (no jitter): band gone too")],
    [("forest_eye_noon_play_walk_heat2.png", "forest_eye noon play, walking (d2 heat)"),
     ("forest_eye_noon_j0_walk_heat2.png", "zero FSR jitter, walking: almost the same (-8 %)"),
     ("forest_eye_noon_native_walk_heat2.png", "native 1080, no upscaler, walking (worse: FSR 3 already helps)")]])
sheet("prop3_shadowedge.png", [
    [("walk_near_16deg_play_ref.jpg", "walk_near 16 deg: the frame"),
     ("walk_near_16deg_play_clock_heat2.png", "clock running (play rate), camera still: bright line = moving shadow edge"),
     ("walk_near_16deg_hard_clock_heat2.png", "hard shadows (K): the same line -- not the soft-shadow filter")]])
